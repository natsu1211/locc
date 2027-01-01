using System.Text.Json.Nodes;

namespace Locc.Tooling
{
    internal sealed class AiTarget
    {
        internal AiTarget(Definition definition, int number, JsonObject context, EditToken? edit, string slot)
        {
            Definition = definition;
            Number = number;
            Context = context;
            Edit = edit;
            HadTranslation = edit?.Slot("current") != null;
            Slot = slot;
        }

        internal Definition Definition { get; }

        internal int Number { get; }

        internal JsonObject Context { get; }

        internal EditToken? Edit { get; set; }

        internal bool HadTranslation { get; }

        internal string Slot { get; set; }

        internal string? Feedback { get; set; }

        internal string? Previous { get; set; }

        internal JsonObject Data()
        {
            var item = Context.DeepClone().AsObject();
            item["n"] = Number;
            var slot = Edit?.Slot(Slot);
            if (slot != null)
            {
                item["translation"] = slot["text"]?.DeepClone();
                item["oldSource"] = slot["source"]?.DeepClone();
                item["issues"] = slot["issues"]?.DeepClone();
            }
            if (Previous != null)
            {
                item["previousTranslation"] = Previous;
            }
            if (Feedback != null)
            {
                item["repair"] = Feedback;
            }
            return item;
        }
    }
}
