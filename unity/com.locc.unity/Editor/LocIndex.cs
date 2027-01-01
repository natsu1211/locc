using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Locc.Uni
{
    // JsonUtility uses the compiler's exact field names.
    [Serializable]
    internal sealed class LocIndex
    {
        [Serializable]
        internal sealed class Argument
        {
            public string name = "";
            public string type = "";
            public string[] values = Array.Empty<string>();
        }

        [Serializable]
        internal sealed class Message
        {
            public string id = "";
            public string key = "";
            public string sourceLocale = "";
            public string text = "";
            public string desc = "";
            public Argument[] args = Array.Empty<Argument>();

            internal string Id => id;

            internal string Key => key;

            internal string Text => text;

            internal string Desc => desc;

            internal string Summary
            {
                get
                {
                    var line = text.IndexOf('\n');
                    return line < 0 ? text : text.Substring(0, line).TrimEnd('\r') + "…";
                }
            }
        }

        public int schemaVersion = 0;
        public Message[] messages = Array.Empty<Message>();

        internal static LocIndex Load(LocSettings settings)
        {
            if (settings == null || !settings.HasMessages || !File.Exists(settings.IndexPath))
            {
                return null;
            }
            var index = JsonUtility.FromJson<LocIndex>(File.ReadAllText(settings.IndexPath));
            if (index == null || index.schemaVersion != 1 || index.messages == null)
            {
                throw new InvalidDataException("Expected a locc schemaVersion 1 message index.");
            }
            index.ValidateMessages();
            return index;
        }

        private void ValidateMessages()
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var message in messages)
            {
                if (message == null || !Guid.TryParseExact(message.id, "D", out _) || string.IsNullOrEmpty(message.key) ||
                    message.text == null || message.desc == null || message.args == null)
                {
                    throw new InvalidDataException("Invalid message in the locc index.");
                }
                names.Clear();
                foreach (var argument in message.args)
                {
                    if (argument == null || string.IsNullOrEmpty(argument.name) || !names.Add(argument.name.Normalize()) ||
                        argument.type is not ("int" or "enum" or "string" or "message") ||
                        argument.type == "enum" && (argument.values is not { Length: > 0 } ||
                            Array.Exists(argument.values, value => value == null)))
                    {
                        throw new InvalidDataException($"Invalid arguments for {message.key}.");
                    }
                }
            }
        }

        internal Message Find(string id)
        {
            return Array.Find(messages, message => string.Equals(message.id, id, StringComparison.OrdinalIgnoreCase));
        }
    }
}
