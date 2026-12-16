using System.Windows.Controls;
using System.Windows.Data;
using System.IO;
using System.Windows.Markup;
using System.Windows.Threading;
using System.Xml.Linq;
using YuGiOhOverlay.Application;
using YuGiOhOverlay.Domain;
using YuGiOhOverlay.UI;

namespace YuGiOhOverlay.UI.Tests;

public sealed class GuideSelectionTests
{
    [Fact]
    public Task DiagnosticRetainsRejectedCandidateAndFreezesWhenGameLosesFocus() => OnDispatcher(async dispatcher =>
    {
        var (model, _, action) = Create(dispatcher);
        var id = action.Combo.Conditions.Alternatives[0][0].CardId;
        var rejected = new CardDetection(id, .5, new(.1, .1, .5, .5));
        var image = System.Windows.Media.Imaging.BitmapSource.Create(2, 2, 96, 96,
            System.Windows.Media.PixelFormats.Gray8, null, new byte[] { 0, 50, 100, 255 }, 2);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        await model.PresentAsync(new("Observation", new(DateTimeOffset.UtcNow, [], false), [],
            DiagnosticPng: stream.ToArray(), DiagnosticDetections: [rejected]), default);
        var preview = model.DiagnosticImage;
        Assert.NotNull(preview);
        Assert.Contains("Non retenue", Assert.Single(model.DiagnosticCards).Name);
        Assert.Empty(model.Hand);
        Assert.Empty(model.Recommendations);

        await model.PresentAsync(new("Suspendu · remettre le jeu au premier plan", new(DateTimeOffset.UtcNow, [], false), []), default);
        model.Suspend();
        Assert.Same(preview, model.DiagnosticImage);
        Assert.Contains("aperçu figé", model.DiagnosticStatus);
        Assert.Empty(model.Recommendations);
        model.ClearDiagnostic();
        Assert.Null(model.DiagnosticImage);
        Assert.Empty(model.DiagnosticCards);
    });

    [Fact]
    public Task DefaultProgressBindingReproducesReadOnlyPropertyCrash() => OnDispatcher(dispatcher =>
    {
        var model = new AssistantViewModel(dispatcher);
        var bar = new ProgressBar();
        try
        {
            var error = Assert.Throws<InvalidOperationException>(() => bar.SetBinding(ProgressBar.ValueProperty,
                new Binding(nameof(model.Progress)) { Source = model }));
            Assert.Contains(nameof(model.Progress), error.Message);
        }
        finally { BindingOperations.ClearBinding(bar, ProgressBar.ValueProperty); }
        return Task.CompletedTask;
    });

    [Fact]
    public Task ProductionProgressXamlLoadsAndTracksGuideWithoutWritingToModel() => OnDispatcher(async dispatcher =>
    {
        // Read the real XAML, so a regression in the view cannot be hidden by a
        // hand-written test binding with a different Mode.
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "OverlayWindow.xaml"));
        var progress = new XElement(Assert.Single(document.Descendants(presentation + "ProgressBar")));
        var wrapper = new XElement(presentation + "Grid", new XAttribute(XNamespace.Xmlns + "x", xaml),
            new XElement(presentation + "Grid.Resources", new XElement(presentation + "SolidColorBrush",
                new XAttribute(xaml + "Key", "Accent"), new XAttribute("Color", "#72E3C2"))), progress);
        var grid = (Grid)XamlReader.Parse(wrapper.ToString());
        var bar = Assert.IsType<ProgressBar>(Assert.Single(grid.Children.Cast<object>()));
        var (model, _, action) = Create(dispatcher);
        grid.DataContext = model;
        await Present(model, [action]);
        await Flush(dispatcher);
        Assert.Equal(0, bar.Value);
        model.MoveStep(1);
        await Flush(dispatcher);
        Assert.Equal(model.Progress, bar.Value, 6);
        Assert.True(bar.Value > 0);
        model.ExitCombo();
        await Flush(dispatcher);
        Assert.Equal(0, bar.Value);
    });

    [Fact]
    public Task OverlayLaysOutHandAndGuideAtMinimumWidth() => OnDispatcher(async dispatcher =>
    {
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
        var overlay = XDocument.Load(Path.Combine(fixtures, "OverlayWindow.xaml")).Root!;
        var theme = XDocument.Load(Path.Combine(fixtures, "Theme.xaml")).Root!;
        var content = overlay.Element(presentation + "Border")!;
        content.Descendants().Attributes().Where(a => a.Name.LocalName is "Click" or "MouseLeftButtonDown").Remove();
        var wrapper = new XElement(presentation + "Grid", new XAttribute(XNamespace.Xmlns + "x", xaml),
            new XElement(presentation + "Grid.Resources", theme), content);
        var grid = (Grid)XamlReader.Parse(wrapper.ToString());
        var (model, _, action) = Create(dispatcher);
        grid.DataContext = model;
        var size = new System.Windows.Size((double)overlay.Attribute("MinWidth")!, 650);
        var scroll = (ScrollViewer)grid.FindName("ContentScroll");
        async Task Layout()
        {
            await Flush(dispatcher);
            grid.Measure(size);
            grid.Arrange(new System.Windows.Rect(size));
            grid.UpdateLayout();
            await Flush(dispatcher);
            Assert.True(scroll.ViewportHeight > 100);
            Assert.Equal(0, scroll.ScrollableWidth);
        }
        CardDetection card = new("demo-a", .91, new(.1, .1, .2, .8)) { IsConfirmed = true };
        var suggestion = action with { MatchedStarters = [new("demo-a", 1)] };
        await model.PresentAsync(new("Observation", new(DateTimeOffset.UtcNow, [card], true), [suggestion]), default);
        await Layout();
        var search = (StackPanel)((StackPanel)scroll.Content).Children[0];
        var hand = Assert.Single(search.Children.OfType<ItemsControl>().Where(c => c is not ListBox));
        Assert.True(hand.ActualHeight > 0);
        Assert.Equal(action.Combo.Id, Assert.Single(search.Children.OfType<ListBox>()).SelectedValue);
        model.ToggleFollow();
        await Layout();
        Assert.Equal(System.Windows.Visibility.Collapsed, search.Visibility);
        Assert.True(scroll.ExtentHeight > 0);
    });

    [Fact]
    public Task FollowingGuideSurvivesHandChangeAndListReset() => OnDispatcher(async dispatcher =>
    {
        var (model, list, action) = Create(dispatcher);
        await Present(model, [action]);
        await Flush(dispatcher);
        Assert.Equal(action, model.Selected);
        model.MoveStep(1);

        await Present(model, []);
        await Flush(dispatcher);

        Assert.Null(list.SelectedItem);
        Assert.Equal(action, model.Selected);
        Assert.Equal(action.Combo.Actions[1], model.StepText);
        model.ToggleFollow();
        Assert.Null(model.Selected);
    });

    [Fact]
    public Task AutomaticSuggestionSurvivesReplacementOfListItems() => OnDispatcher(async dispatcher =>
    {
        var (model, list, action) = Create(dispatcher);
        await Present(model, [action]);
        await Flush(dispatcher);
        var next = action with { Confidence = .91 };

        await Present(model, [next]);
        await Flush(dispatcher);

        Assert.Equal(next, model.Selected);
        Assert.Equal(next.Combo.Id, list.SelectedValue);
        await Present(model, []);
        await Flush(dispatcher);
        Assert.Null(model.Selected);
    });

    [Fact]
    public Task ManualSelectionSurvivesScoreAndListChangesAndShowsActualStarters() => OnDispatcher(async dispatcher =>
    {
        var (model, list, first) = Create(dispatcher);
        var second = first with
        {
            Combo = first.Combo with { Id = "second", Title = "Autre chemin" },
            MatchedStarters = [new("demo-a", 2), new("demo-b", 1)]
        };
        await Present(model, [first, second]);
        await Flush(dispatcher);
        Assert.Equal("2 × Carte Démo A + Carte Démo B", model.Suggestions[1].Starters);
        list.SelectedIndex = 1;
        await Flush(dispatcher);
        Assert.Equal(second, model.Selected);
        var rows = list.ItemsSource;
        await Present(model, [first, second with { Confidence = .83 }]);
        await Flush(dispatcher);
        Assert.Same(rows, list.ItemsSource);
        Assert.Equal(.83, model.Selected!.Confidence);
        await Present(model, [second, first]);
        await Flush(dispatcher);
        Assert.Equal(0, list.SelectedIndex);
        Assert.Equal(second, model.Selected);
        await Present(model, [first]);
        await Flush(dispatcher);
        Assert.Equal(first.Combo.Id, list.SelectedValue);
        Assert.Equal(first, model.Selected);
    });

    [Fact]
    public Task HandKeepsScreenOrderAndEmptySearchHidesGuide() => OnDispatcher(async dispatcher =>
    {
        var (model, _, _) = Create(dispatcher);
        CardDetection left = new("demo-b", .82, new(.1, .1, .2, .8)) { IsConfirmed = true };
        CardDetection right = new("demo-a", .99, new(.6, .1, .2, .8));
        await model.PresentAsync(new("Observation", new(DateTimeOffset.UtcNow, [right, left], false), []), default);
        Assert.Equal("Carte Démo B", model.Hand[0].Name);
        Assert.True(model.Hand[0].IsConfirmed);
        Assert.False(model.Hand[1].IsConfirmed);
        Assert.Contains("confirmation", model.SearchHint);
        await model.PresentAsync(new("Observation", new(DateTimeOffset.UtcNow, [left], true), []), default);
        Assert.Contains("Aucun combo", model.SearchHint);
        Assert.Equal(System.Windows.Visibility.Collapsed, model.SelectionVisibility);
        Assert.False(model.CanGoForward);
        await Present(model, []);
        Assert.Contains("zone de main", model.SearchHint);
    });

    [Fact]
    public Task FollowHidesStartersAndExitRejectsLateObservation() => OnDispatcher(async dispatcher =>
    {
        var (model, _, action) = Create(dispatcher);
        await Present(model, [action]);
        var beforeFollow = model.Session.Snapshot.Revision;
        model.ToggleFollow();
        Assert.True(model.IsFollowing);
        Assert.Empty(model.Hand); Assert.Empty(model.Recommendations);
        Assert.Equal("Quitter le combo", model.FollowLabel);
        await model.PresentAsync(new("Old hand", new(DateTimeOffset.UtcNow, [], true), [action], SessionRevision: beforeFollow), default);
        Assert.Empty(model.Recommendations); Assert.Equal(action, model.Selected);
        var duringGuide = model.Session.Snapshot.Revision;
        model.ExitCombo();
        await model.PresentAsync(new("Late guide", new(DateTimeOffset.UtcNow, [], true), [action], SessionRevision: duringGuide), default);
        Assert.Null(model.Selected); Assert.Empty(model.Recommendations); Assert.False(model.IsFollowing);
    });

    [Fact]
    public Task SuspendKeepsComboAndStepUntilExplicitExit() => OnDispatcher(async dispatcher =>
    {
        var (model, _, action) = Create(dispatcher);
        await Present(model, [action]);
        model.MoveStep(1);
        var revision = model.Session.Snapshot.Revision;
        model.Suspend();
        Assert.True(model.IsFollowing);
        Assert.Equal(action.Combo.Actions[1], model.StepText);
        Assert.True(model.Session.Snapshot.Revision > revision);
        model.ExitCombo(); Assert.False(model.IsFollowing);
    });

    [Fact]
    public void StructuredGuideSeparatesCardActionDetailAndChoices()
    {
        var step = new ComboStep([new("a", "Card A", "Invoquer", "Normal summon", "arrow")], "Choose",
            [new("If allowed", [new([new("b", "Card B", "Ajouter", "To hand", "")], "", [])])]);
        var lines = GuideTextFormatter.Format(step, "fallback");
        Assert.Equal("Card A", lines[0].CardName); Assert.Equal("Invoquer", lines[0].Badge);
        Assert.Equal("Normal summon", lines[0].Detail); Assert.Equal("Puis ↓", lines[0].Connector);
        Assert.True(lines[1].IsBranch); Assert.Equal("Card B", lines[2].CardName);
        Assert.Equal("Text\nNext & more", GuideTextFormatter.PlainText("<p>Text</p>Next &amp; more"));
    }

    private static (AssistantViewModel Model, ListBox List, RecommendedAction Action) Create(Dispatcher dispatcher)
    {
        var catalog = new DemoSession().Catalog;
        var model = new AssistantViewModel(dispatcher);
        model.SetCatalog(catalog);
        XNamespace presentation = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var document = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "OverlayWindow.xaml"));
        var list = (ListBox)XamlReader.Parse(Assert.Single(document.Descendants(presentation + "ListBox")).ToString());
        list.DataContext = model;
        return (model, list, new(catalog.Rules[0], .95, "Synthetic hand"));
    }

    private static Task Present(AssistantViewModel model, IReadOnlyList<RecommendedAction> recommendations) =>
        model.PresentAsync(new("Observation", new(DateTimeOffset.UtcNow, [], true), recommendations), default);

    private static Task Flush(Dispatcher dispatcher) => dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;

    internal static async Task OnDispatcher(Func<Dispatcher, Task> test)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try { await test(dispatcher); completion.SetResult(); }
                catch (Exception ex) { completion.SetException(ex); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}
