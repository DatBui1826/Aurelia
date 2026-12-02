using Aurelia.Audio;

namespace Aurelia.App;

internal readonly record struct EqChoice(ParametricEqualizer? Settings, bool Enabled, HeadphonePreset? Source)
{
    public ParametricEqualizer? Active => Enabled ? Settings : null;

    public static bool SameSettings(ParametricEqualizer? first, ParametricEqualizer? second) =>
        ReferenceEquals(first, second) || (first is not null && second is not null &&
            first.PreampDb == second.PreampDb && first.Bands.SequenceEqual(second.Bands));
}

internal sealed record EqSelection(EqChoice Current = default, EqChoice? Previous = null)
{
    public EqSelection Apply(ParametricEqualizer settings, HeadphonePreset? source) =>
        Current.Enabled && EqChoice.SameSettings(Current.Settings, settings) && Current.Source == source
            ? this
            : new EqSelection(new EqChoice(settings, true, source), Current);

    public EqSelection Toggle() => Current.Settings is null
        ? this
        : this with { Current = Current with { Enabled = !Current.Enabled } };

    public EqSelection Undo() => Previous is { } previous ? new EqSelection(previous) : this;
}

internal sealed class EqAudition(ParametricEqualizer? original, Func<ParametricEqualizer?, Task> apply,
    Func<ParametricEqualizer?, Task>? restoreOnClose = null)
{
    public ParametricEqualizer? Draft { get; private set; }

    public Task ListenAsync(ParametricEqualizer? draft) => ChangeAsync(draft, apply);

    public Task RestoreAsync() => ListenAsync(null);

    public Task RestoreOnCloseAsync() => ChangeAsync(null, restoreOnClose ?? apply);

    private async Task ChangeAsync(ParametricEqualizer? draft, Func<ParametricEqualizer?, Task> change)
    {
        if (EqChoice.SameSettings(Draft, draft))
        {
            return;
        }

        await change(draft ?? original);
        Draft = draft;
    }
}
