#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Locc.Uni
{
    [Serializable]
    internal sealed class LocSourceDraft
    {
        public string Key = "";
        public string Text = "";
        public string Description = "";
        public List<LocSourceArgument> Arguments = new List<LocSourceArgument>();

        internal bool Matches(LocSourceDraft other)
        {
            return Key == other.Key && Text == other.Text && Description == other.Description && SameArguments(other);
        }

        internal bool SameArguments(LocSourceDraft other)
        {
            if (Arguments.Count != other.Arguments.Count)
            {
                return false;
            }
            for (var i = 0; i < Arguments.Count; i++)
            {
                if (!Arguments[i].Matches(other.Arguments[i]))
                {
                    return false;
                }
            }
            return true;
        }

        // Reapply only the fields explicitly changed in this window. Arguments are one CLI field.
        internal void KeepEdits(LocSourceDraft opened, LocSourceDraft mine)
        {
            if (mine.Key != opened.Key)
            {
                Key = mine.Key;
            }
            if (mine.Text != opened.Text)
            {
                Text = mine.Text;
            }
            if (mine.Description != opened.Description)
            {
                Description = mine.Description;
            }
            if (!mine.SameArguments(opened))
            {
                Arguments = mine.Arguments;
            }
        }

        internal string Summary()
        {
            var text = new StringBuilder(Key).AppendLine().Append(Text);
            if (Description.Length > 0)
            {
                text.AppendLine().Append(LocUi.Description).Append("  ").Append(Quote(Description));
            }
            foreach (var argument in Arguments)
            {
                text.AppendLine().Append(argument.Name).Append(" · ").Append(argument.Type).Append(" · ").Append(argument.Usage);
                if (argument.Description.Length > 0)
                {
                    text.Append(" · ").Append(Quote(argument.Description));
                }
                if (argument.Type == "enum")
                {
                    text.AppendLine().Append(LocUi.EnumValues).Append("  ").AppendJoin(", ", argument.Values.Select(Quote));
                }
                if (argument.Examples.Count > 0)
                {
                    text.AppendLine().Append(LocUi.Examples).Append("  ").AppendJoin(", ", argument.Examples.Select(Quote));
                }
            }
            return text.ToString();
        }

        private static string Quote(string value)
        {
            var escaped = value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r");
            return "\"" + escaped + "\"";
        }
    }
}
