using System.ComponentModel;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Windows;
using System.Globalization;
using System.Windows.Threading;
using YuGiOhOverlay.Application;
using YuGiOhOverlay.Domain;

namespace YuGiOhOverlay.UI;

public sealed record HandItem(string Name, string Confidence, NormalizedRect Zone, bool IsConfirmed);
public sealed record SuggestionRow(string Id, string Title, string Starters, string Length);

public sealed class AssistantViewModel(Dispatcher dispatcher, GuideSession? session = null) : INotifyPropertyChanged, IOverlayPresenter
{
    private ComboCatalog? _catalog;
    private RecommendedAction? _selected;
    public GuideSession Session { get; } = session ?? new GuideSession();
    public bool IsFollowing => Session.Snapshot.IsFollowing;
    public Visibility SearchVisibility => IsFollowing ? Visibility.Collapsed : Visibility.Visible;
    public Visibility GuideVisibility => IsFollowing ? Visibility.Visible : Visibility.Collapsed;
    public bool AutoAdvance
    {
        get => Session.Snapshot.AutoAdvance;
        set { Session.SetAutoAdvance(value); GuideStatus = value ? "Observation automatique activée" : "Progression manuelle"; Refresh(); }
    }
    public string Status { get; private set; } = "Observation · configuration requise";
    public string GuideStatus { get; private set; } = "";
    public string DeckName => _catalog?.DeckName ?? "Aucun deck synchronisé";
    public IReadOnlyList<HandItem> Hand { get; private set; } = [];
    public IReadOnlyList<RecommendedAction> Recommendations { get; private set; } = [];
    public IReadOnlyList<SuggestionRow> Suggestions { get; private set; } = [];
    public string SearchHint { get; private set; } = "";
    public Visibility HintVisibility => SearchHint.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SelectionVisibility => Selected is null ? Visibility.Collapsed : Visibility.Visible;
    public bool CanGoBack => StepIndex > 0 || Session.Snapshot.Completed;
    public bool CanGoForward => Selected is not null && StepIndex + 1 < Selected.Combo.Actions.Count;
    public BitmapSource? DiagnosticImage { get; private set; }
    public IReadOnlyList<HandItem> DiagnosticCards { get; private set; } = [];
    public string DiagnosticStatus { get; private set; } = "";
    private string _diagnosticDetails = "";
    public string Timing { get; private set; } = "";
    public RecommendedAction? Selected => _selected;
    public string? SelectedSuggestionId
    {
        get => IsFollowing ? null : Selected?.Combo.Id;
        set
        {
            if (IsFollowing || value is null || value == Selected?.Combo.Id) return;
            if (Recommendations.FirstOrDefault(r => r.Combo.Id == value) is not { } choice) return;
            _selected = choice;
            Refresh();
        }
    }
    private string CardName(string? id) => _catalog?.Cards.FirstOrDefault(c => c.Id == id)?.Name ?? id ?? "Inconnue";
    private string Starters(RecommendedAction recommendation) => string.Join(" + ", recommendation.MatchedStarters
        .Select(r => (r.Count > 1 ? $"{r.Count} × " : "") + CardName(r.CardId)));
    private void SetSuggestions(IReadOnlyList<RecommendedAction> actions, string hint = "")
    {
        SearchHint = hint;
        Recommendations = actions;
        // Keep ListBox containers and scroll position when only scores change.
        var rows = actions.Select(r => new SuggestionRow(r.Combo.Id, GuideTextFormatter.PlainText(r.Combo.Title),
            Starters(r), r.Combo.Actions.Count == 1 ? "1 étape" : $"{r.Combo.Actions.Count} étapes")).ToArray();
        if (!Suggestions.SequenceEqual(rows)) Suggestions = rows;
        if (!IsFollowing)
            _selected = actions.FirstOrDefault(r => r.Combo.Id == Selected?.Combo.Id) ?? actions.FirstOrDefault();
    }
    private int StepIndex => Session.Snapshot.StepIndex;
    public string ComboTitle => GuideTextFormatter.PlainText(Selected?.Combo.Title ?? "");
    public string StepLabel => Selected is null ? "GUIDE DE COMBO" : Session.Snapshot.Completed ? "DERNIÈRE ÉTAPE OBSERVÉE" : $"ÉTAPE {StepIndex + 1} / {Selected.Combo.Actions.Count}";
    public string StepText => Selected?.Combo.Actions.ElementAtOrDefault(StepIndex) ?? "";
    public IReadOnlyList<GuideLine> StepLines => GuideTextFormatter.Format(Selected?.Combo.GuideSteps?.ElementAtOrDefault(StepIndex), StepText);
    public string NextStep => Selected is not null && StepIndex + 1 < Selected.Combo.Actions.Count
        ? "Ensuite · " + GuideTextFormatter.Summary(Selected.Combo.GuideSteps?.ElementAtOrDefault(StepIndex + 1), Selected.Combo.Actions[StepIndex + 1]) : "Dernière étape du guide";
    public double Progress => Selected is null ? 0 : 100.0 * (Session.Snapshot.Completed ? Selected.Combo.Actions.Count : StepIndex) / Selected.Combo.Actions.Count;
    public string ExpectedOutcome => Session.Snapshot.Completed ? "Résultat final observé · Quitter le combo pour reprendre la recherche."
        : Session.Snapshot.Cue is not { } cue ? "Cette étape nécessite une validation manuelle."
        : "À observer : " + string.Join(" + ", cue.Cards.Select(r => $"{r.Count} × {_catalog?.Cards.FirstOrDefault(c => c.Id == r.CardId)?.Name ?? r.CardId}"))
            + (cue.Area == ObservationArea.Hand ? " ajouté(s) à la main" : " apparu(s) sur ton terrain");
    public string Confidence => Selected is null ? "" : $"Score visuel {Selected.Confidence:P0} · tri par popularité";
    public string Prerequisites => Selected is null ? "" : (Selected.Combo.RequiredCards.Count > 0
        ? "Cartes requises · " + string.Join(" · ", Selected.Combo.RequiredCards) + "\n" : "") + "Vérifie le terrain et les ressources.";
    public string Notes => GuideTextFormatter.PlainText(Selected?.Combo.Explanation ?? "");
    public string Attribution => _catalog?.DeckId == "demo" ? "Démo locale · données fictives" : Selected is null ? "Master Duel Meta" : "Master Duel Meta · " + Selected.Combo.Author;
    public string FollowLabel => IsFollowing ? "Quitter le combo" : "Suivre ce combo";

    public void SetCatalog(ComboCatalog catalog) { _catalog = catalog; Reset(); }
    public void Reset()
    {
        Session.Exit(); Status = "Suspendu"; GuideStatus = ""; Timing = "";
        Hand = []; SetSuggestions([]); ClearDiagnostic(); Refresh();
    }
    public void Suspend()
    {
        Session.RestartObservation();
        Status = "Suspendu"; Timing = ""; Hand = []; SetSuggestions([]); FreezeDiagnostic();
        GuideStatus = IsFollowing ? "Combo conservé · relance l’observation pour reprendre" : "";
        Refresh();
    }
    public void ToggleFollow()
    {
        if (IsFollowing) { ExitCombo(); return; }
        if (Selected is null) return;
        Session.Follow(Selected.Combo);
        Hand = []; SetSuggestions([]); ClearDiagnostic();
        Status = "Suivi du combo · recherche suspendue";
        GuideStatus = "Observation de l’étape en préparation";
        Refresh();
    }
    public void ExitCombo()
    {
        Session.Exit(); Hand = []; SetSuggestions([]); ClearDiagnostic();
        Status = "Observation · nouvelle stabilisation de la main"; GuideStatus = ""; Refresh();
    }
    public void MoveStep(int delta)
    {
        if (Selected is null || delta < 0 && !CanGoBack || delta > 0 && !CanGoForward) return;
        if (!IsFollowing) ToggleFollow();
        Session.Move(delta);
        GuideStatus = "Étape choisie manuellement · nouvelle observation";
        Refresh();
    }

    public Task PresentAsync(ObservationResult result, CancellationToken cancellationToken) => dispatcher.InvokeAsync(() =>
    {
        if (result.SessionRevision is { } revision && revision != Session.Snapshot.Revision) return;
        Status = result.Status;
        GuideStatus = result.GuideStatus;
        var observedCards = result.State.Hand.OrderBy(d => d.Zone.X).Select(d => new HandItem(
            CardName(d.CardId), $"{d.Confidence:P0}", d.Zone, result.State.IsStable || d.IsConfirmed)).ToArray();
        Hand = IsFollowing ? [] : observedCards;
        if (!IsFollowing)
        {
            var hint = result.Recommendations.Count > 0 || result.Area == ObservationArea.None || !result.State.IsStable && Hand.Count == 0 ? ""
                : !result.State.IsStable ? "Garde la main visible pendant la confirmation des cartes."
                : Hand.Count == 0 ? "Vérifie la zone de main et le deck sélectionné dans les réglages."
                : "Aucun combo du deck ne correspond aux cartes confirmées.";
            SetSuggestions(result.Recommendations, hint);
        }
        if (result.DiagnosticPng is { } bytes)
        {
            var candidates = result.DiagnosticDetections ?? result.State.Hand;
            var diagnostic = candidates.Where(d => d.Zone.IsValid && double.IsFinite(d.Confidence))
                .Select(d => (Detection: d, Accepted: result.State.Hand.FirstOrDefault(c => c.CardId == d.CardId && c.Zone == d.Zone && c.Confidence == d.Confidence))).ToArray();
            DiagnosticCards = diagnostic.Select(d => new HandItem(
                (d.Accepted is not null ? "Identifiée · " : "Non retenue · correspondance possible : ")
                    + CardName(d.Detection.CardId),
                $"{d.Detection.Confidence:P0}", d.Detection.Zone, d.Accepted is not null && (result.State.IsStable || d.Accepted.IsConfirmed))).ToArray();
            using var stream = new MemoryStream(bytes);
            var image = new BitmapImage();
            image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.EndInit(); image.Freeze();
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen())
            {
                context.DrawImage(image, new Rect(0, 0, image.PixelWidth, image.PixelHeight));
                for (var index = 0; index < DiagnosticCards.Count; index++)
                {
                    var item = DiagnosticCards[index];
                    var box = new Rect(item.Zone.X * image.PixelWidth, item.Zone.Y * image.PixelHeight,
                        item.Zone.Width * image.PixelWidth, item.Zone.Height * image.PixelHeight);
                    context.DrawRectangle(null, new Pen(diagnostic[index].Accepted is null ? Brushes.Orange : item.IsConfirmed ? Brushes.Aquamarine : Brushes.Wheat, 2), box);
                    var label = new FormattedText(item.Name + " " + item.Confidence, CultureInfo.CurrentUICulture,
                        FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.White, 1);
                    var origin = new Point(box.Left, Math.Max(0, box.Top - label.Height));
                    context.DrawRectangle(Brushes.Black, null, new Rect(origin.X, origin.Y, label.Width, label.Height));
                    context.DrawText(label, origin);
                }
            }
            var preview = new RenderTargetBitmap(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Pbgra32);
            preview.Render(drawing); preview.Freeze();
            DiagnosticImage = preview;
            var area = result.Area == ObservationArea.AlliedField ? "Terrain allié" : "Main";
            _diagnosticDetails = $"{area} · {image.PixelWidth} × {image.PixelHeight} px · {result.State.ObservedAt.ToLocalTime():HH:mm:ss} · "
                + $"{observedCards.Length} retenue(s) / {candidates.Count} correspondance(s) visuelle(s). "
                + "Orange : score insuffisant ou identité ambiguë. Recherche limitée aux illustrations du catalogue.";
            DiagnosticStatus = _diagnosticDetails;
        }
        else FreezeDiagnostic();
        Timing = $"{result.ElapsedMilliseconds:F0} ms · capture {result.CaptureMilliseconds:F0} / vision {result.RecognitionMilliseconds:F0} / décision {result.DecisionMilliseconds:F0} ms\n"
            + (IsFollowing ? "Suivi de l’étape uniquement · recherche de starters arrêtée" : $"{Hand.Count} carte(s) identifiée(s) · {Recommendations.Count} combo(s) compatible(s)");
        Refresh();
    }, DispatcherPriority.Background, cancellationToken).Task;

    public void ClearDiagnostic()
    {
        DiagnosticImage = null; DiagnosticCards = []; DiagnosticStatus = ""; _diagnosticDetails = "";
        Refresh();
    }

    private void FreezeDiagnostic()
    {
        if (DiagnosticImage is not null)
            DiagnosticStatus = "DERNIÈRE CAPTURE · aperçu figé, aucune détection en cours. " + _diagnosticDetails;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
}
