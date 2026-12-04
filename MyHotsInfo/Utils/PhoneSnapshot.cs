using MyHotsInfo.Extensions;
using MyHotsInfo.Pages;

namespace MyHotsInfo.Utils;

/// <summary>
/// The prematch page's current state, for the phone view: <see cref="Prematch"/> sets it each
/// time it shows a new draft or loading screen. Only touched on the main thread.
/// </summary>
public class PrematchState {
    public PrematchViewModel? Current { get; private set; }

    /// <summary>When <see cref="Current"/> was set.</summary>
    public DateTimeOffset? Since { get; private set; }

    public void Set(PrematchViewModel? vm) {
        if (ReferenceEquals(vm, Current)) {
            return;
        }

        Current = vm;
        Since = vm is null ? null : DateTimeOffset.Now;
    }
}

/// <summary>
/// What the phone view shows, as plain data to send as JSON: the prematch page's teams, slots
/// and profiles as they are now, and the profile reader's state. Heroes are given as portrait
/// keys, served at <c>/img/{key}</c> (and <c>/img/{key}_circle</c>).
/// </summary>
public static class PhoneSnapshot {
    public sealed record State(Reader Reader, Match? Match);

    public sealed record Reader(string State, string Detail);

    public sealed record Match(bool Loading, string? Error, string? Since, List<Team> Teams);

    public sealed record Team(string Title, string Accent, List<Hero?> Bans, List<Slot> Slots);

    /// <summary>A locked ban or pick; <see cref="Key"/> is null for a ban the team let time out.</summary>
    public sealed record Hero(string? Name, string? Key);

    public sealed record Slot(
        string Name,
        string? Status,
        bool IsMe,
        Hero? Pick,
        List<Candidate> Candidates,
        List<Candidate> Folded,
        string? FoldedText,
        Profile? Profile);

    public sealed record Candidate(
        string BattleTag,
        string Tag,
        int Games,
        string WithYou,
        string Against,
        string LastMet,
        List<HeroRecord> Heroes);

    public sealed record HeroRecord(string Name, string? Key, int Games, int Wins);

    public sealed record Profile(string? Headline, string? Age, List<ProfileHero> MostPlayed, List<ProfileHero> TopXp, List<ProfileHero> Recent);

    public sealed record ProfileHero(string Name, string? Key, string Tip, string? Count);

    /// <summary>Reads the current state. Call on the main thread, where the page's objects change.</summary>
    public static State Build(PrematchState prematch, ProfileScanStatus reader) =>
        new(new(reader.State.ToString(), reader.Detail), prematch.Current is { } vm ? ToMatch(vm, prematch.Since) : null);

    private static Match ToMatch(PrematchViewModel vm, DateTimeOffset? since) =>
        new(vm.IsLoading, vm.Error, since?.ToString("HH:mm"),
            vm is { MyTeam: { } mine, OtherTeam: { } other } ? [ToTeam(mine), ToTeam(other)] : []);

    private static Team ToTeam(PrematchTeam t) =>
        new(t.Title, Hex(t.Accent), [.. t.Draft.Bans.Select(ToHero)], [.. t.Slots.Select(ToSlot)]);

    private static Hero? ToHero(DraftHeroSlot s) => s.HasHero ? new(s.Hero, Key(s.Hero)) : s.Skipped ? new(null, null) : null;

    private static Slot ToSlot(PrematchSlot s) =>
        new(s.Name, s.Status, s.IsMe == true, ToHero(s.Pick),
            [.. s.Candidates.Select(ToCandidate)], [.. s.Folded.Select(ToCandidate)], s.FoldedText,
            s.Profile.HasProfile
                ? new(s.Profile.Headline, s.Profile.Age, ToHeroes(s.Profile.MostPlayed), ToHeroes(s.Profile.TopXp), ToHeroes(s.Profile.Recent))
                : null);

    private static Candidate ToCandidate(PrematchCandidate c) =>
        new(c.BattleTag, c.Tag, c.NumGames, c.WithYou, c.Against, c.LastMet,
            [.. c.Heroes.Select(h => new HeroRecord(h.Hero, Key(h.Hero), h.NumGames, h.Wins))]);

    private static List<ProfileHero> ToHeroes(List<Pages.ProfileHero> heroes) =>
        [.. heroes.Select(h => new ProfileHero(h.Hero, Key(h.Hero), h.ToolTip, h.Count))];

    /// <summary>The portrait's key, as <see cref="HeroToImageConverter"/> makes its file name.</summary>
    private static string? Key(string? hero) => hero.Strip();

    private static string Hex(Color c) => $"#{(int)(c.Red * 255):X2}{(int)(c.Green * 255):X2}{(int)(c.Blue * 255):X2}";
}
