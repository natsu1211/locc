using System;
using System.Text.Json.Nodes;
using Locc.Tooling;
using Microsoft.AspNetCore.Http;

namespace Locc.Studio
{
    internal sealed partial class WorkspaceSession
    {
        internal JsonObject Source(Guid id)
        {
            var source = _store.GetSource(id.ToString("D"));
            var message = source["message"]!;
            var generated = source["generated"]!.GetValue<bool>();
            return new JsonObject
            {
                ["edit"] = generated ? null : Remember(source),
                ["key"] = source["key"]!.ToString(),
                ["sourceLocale"] = source["sourceLocale"]!.ToString(),
                ["generated"] = generated,
                ["text"] = message["text"]!.ToString(),
                ["desc"] = message["desc"]?.ToString() ?? "",
                ["args"] = SourceRequest.EncodeExamples(message["args"])
            };
        }

        internal IResult WriteSource(SourceRequest request)
        {
            JsonObject? expected = null;
            if (request.Edit != null && !_edits.TryGetValue(request.Edit, out expected))
            {
                return Conflict("The edit expired. Reload the definition and compare changes.", null);
            }
            if (!request.DecodeExamples())
            {
                return Results.UnprocessableEntity(new { diagnostic = new Diagnostic("E-SCHEMA", "Expected a signed 64-bit integer example.") });
            }
            try
            {
                var result = expected == null
                    ? _commands.Add(request.Key, request.Text, request.Args.Count == 0 ? null : request.Args,
                        request.Desc.Length == 0 ? null : request.Desc)
                    : _commands.Set(expected["key"]!.ToString(), expected, new JsonObject
                    {
                        ["key"] = request.Key,
                        ["text"] = request.Text,
                        ["desc"] = request.Desc,
                        ["args"] = request.Args
                    });
                if (request.Edit != null)
                {
                    _edits.Remove(request.Edit);
                }
                Invalidate();
                return Results.Ok(new { id = result.Changes[0].Id, key = request.Key });
            }
            catch (ProjectError error) when (expected != null && error.Code is "E-CONFLICT" or "E-INPUT-CHANGED")
            {
                Invalidate();
                var id = Guid.Parse(expected["message"]!["id"]!.ToString());
                JsonObject? latest;
                try
                {
                    latest = Source(id);
                }
                catch (ProjectError missing) when (missing.Code == "E-REF-MISSING")
                {
                    latest = null;
                }
                return Conflict(error.Message, latest);
            }
        }
    }
}
