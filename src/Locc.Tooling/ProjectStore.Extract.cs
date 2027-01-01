using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    public sealed partial class ProjectStore
    {
        private static readonly Guid s_extractionNamespace = new Guid("8b2d1ce0-986d-4ad3-8061-7dd5de04eb33");

        /// <summary>Derives an RFC UUIDv5 from the permanent, project-wide business key, independent of display names.</summary>
        public static Guid ExtractedId(string businessKey)
        {
            Schema.Require(!string.IsNullOrWhiteSpace(businessKey) && CatalogRules.ValidText(businessKey),
                "A stable business key is required.");
            var input = new byte[16 + Encoding.UTF8.GetByteCount(businessKey)];
            s_extractionNamespace.TryWriteBytes(input, true, out _);
            Encoding.UTF8.GetBytes(businessKey, input.AsSpan(16));
            var result = SHA1.HashData(input);
            result[6] = (byte)((result[6] & 0x0f) | 0x50);
            result[8] = (byte)((result[8] & 0x3f) | 0x80);
            return new Guid(result.AsSpan(0, 16), true);
        }

        /// <summary>Imports one complete source table. Hand-authored shards are never replaced.</summary>
        public StoreResult Extract(string input, bool dryRun = false)
        {
            using var stream = new FileStream(input, FileMode.Open, FileAccess.Read, FileShare.Read);
            var size = stream.Length;
            Schema.Require(size > 0 && size <= ProjectSnapshot.MaxFileBytes, "Invalid table size.");
            var bytes = new byte[size];
            stream.ReadExactly(bytes);
            var table = ProjectFiles.Parse(bytes);
            var root = JsonSerializer.SerializeToElement(table);
            root.Fields("schemaVersion", "namespace", "sourceLocale", "defaults", "rows");
            Schema.Version(root);
            var ns = root.Text("namespace");
            Schema.Require(ns.Length <= 192 && ns.Split('.').All(Profile.IsToken), "Invalid table namespace.");
            var path = $"messages/{ns}.json";
            var project = new AuthoringProject(_root, allowEmpty: true);
            if (project.Snapshot.Files.ContainsKey(path))
            {
                var previous = project.Document(path);
                if (previous["generated"]?.GetValue<bool>() != true || previous["namespace"]!.ToString() != ns)
                {
                    throw new ProjectError("E-PROTECTED", "The requested output is hand-authored or belongs to another table.", path);
                }
            }

            var messages = new JsonObject();
            foreach (var row in root.Field("rows", JsonValueKind.Array).EnumerateArray())
            {
                Schema.Require(row.ValueKind == JsonValueKind.Object && !row.TryGetProperty("id", out _),
                    "Table rows must not supply UUIDs.");
                var name = row.Text("name");
                Schema.Require(Profile.IsToken(name), "Invalid extracted name.");
                if (messages.ContainsKey(name))
                {
                    throw new ProjectError("E-KEY-DUP", "Two extracted messages have the same key.", path);
                }
                var id = ExtractedId(row.Text("businessKey")).ToString("D");
                var message = new JsonObject { ["id"] = id };
                foreach (var property in row.EnumerateObject())
                {
                    if (property.Name is not ("name" or "businessKey"))
                    {
                        message[property.Name] = JsonNode.Parse(property.Value.GetRawText());
                    }
                }
                messages.Add(name, message);
                project.Changes.Add(new StoreChange(id, ns + "." + name));
            }
            table.Remove("rows");
            table["generated"] = true;
            table["messages"] = messages;
            project.Write(path, table);
            return project.Finish(dryRun, reader =>
            {
                ValidateNames(reader.Messages.Values);
                foreach (var definition in reader.Messages.Values.Where(message => message.File == path))
                {
                    ValidatePattern(reader, definition);
                }
            });
        }
    }
}
