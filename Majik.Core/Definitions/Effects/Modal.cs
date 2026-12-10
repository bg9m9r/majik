using Majik.Core.Game;

namespace Majik.Core.Definitions;

public abstract partial record EffectDef
{
    /// <summary>"Choose one -": the modes chosen as the spell was cast (CR 700.2), done in
    /// the order printed (CR 700.2d). A mode's targets are its own (CR 700.2c): the spell
    /// lays them out mode by mode, and a mode reads its own slots.</summary>
    public sealed record Modal : EffectDef
    {
        public Modal(int min, int max, Seq<ModeDef> modes)
        {
            if (modes.Count < 2) throw new ArgumentException("A modal spell has at least two modes.", nameof(modes));
            if (min < 0 || min > max) throw new ArgumentException($"Cannot choose {min} to {max} modes.", nameof(min));
            if (max > modes.Count) throw new ArgumentException($"Cannot choose {max} of {modes.Count} modes.", nameof(max));
            Min = min;
            Max = max;
            Modes = modes;
        }

        public int Min { get; }

        public int Max { get; }

        public Seq<ModeDef> Modes { get; }

        internal override IEnumerable<LinkDef> Links => Modes.SelectMany(mode => mode.Effect.Links);

        internal override async ValueTask Resolve(EffectContext context)
        {
            var offsets = ModalTargetLayout.Offsets(Modes.Select(mode => mode.Targets.Count).ToArray(), out _);
            foreach (var mode in ChosenModes.InPrintedOrder(context.ChosenModes, Modes.Count, Max))
            {
                var own = context.ForMode(mode, offsets[mode], Math.Max(1, Modes[mode].Targets.Count));
                await Modes[mode].Effect.Resolve(own).ConfigureAwait(false);
            }
        }
    }
}
