namespace Gpui.Samples.FileExplorer.Tests;

public class SortingTests
{
    private static FileEntry File(string name, long size = 0, int day = 1) =>
        new("/x/" + name, EntryKind.File, size, new DateTime(2026, 1, day), default);

    private static FileEntry Folder(string name, int day = 1) =>
        new("/x/" + name, EntryKind.Folder, 0, new DateTime(2026, 1, day), default);

    [Fact]
    public void NaturalOrderComparesDigitRunsByValueAndIgnoresCase()
    {
        string[] names = ["file10.txt", "File2.txt", "file1.txt", "file02.txt", "alpha", "Beta"];
        Array.Sort(names, NaturalComparer.Instance);
        Assert.Equal(["alpha", "Beta", "file1.txt", "File2.txt", "file02.txt", "file10.txt"], names);
    }

    [Fact]
    public void FoldersComeFirstInEitherDirection()
    {
        List<FileEntry> entries = [File("a.txt", 5), Folder("z"), File("b.txt", 1), Folder("m")];
        entries.Sort(new SortSpec(SortColumn.Name, SortDirection.Descending).Comparer);
        Assert.Equal(["z", "m", "b.txt", "a.txt"], entries.Select(e => e.Name));
        entries.Sort(new SortSpec(SortColumn.Size, SortDirection.Ascending).Comparer);
        Assert.Equal(["m", "z", "b.txt", "a.txt"], entries.Select(e => e.Name));
    }

    [Fact]
    public void ToggledFlipsTheSameColumnAndStartsNewColumnsInTheirNaturalDirection()
    {
        SortSpec spec = SortSpec.Default;
        Assert.Equal(new SortSpec(SortColumn.Name, SortDirection.Descending), spec.Toggled(SortColumn.Name));
        Assert.Equal(new SortSpec(SortColumn.Size, SortDirection.Descending), spec.Toggled(SortColumn.Size));
        Assert.Equal(new SortSpec(SortColumn.DateModified, SortDirection.Descending), spec.Toggled(SortColumn.DateModified));
        Assert.Equal(new SortSpec(SortColumn.Kind, SortDirection.Ascending), spec.Toggled(SortColumn.DateModified).Toggled(SortColumn.Kind));
    }

    [Fact]
    public void KindSortGroupsByDescriptionThenName()
    {
        List<FileEntry> entries = [File("b.png"), File("a.md"), File("a.png"), File("c.csv")];
        entries.Sort(new SortSpec(SortColumn.Kind, SortDirection.Ascending).Comparer);
        Assert.Equal(["c.csv", "a.md", "a.png", "b.png"], entries.Select(e => e.Name));
    }
}

public class FormattingTests
{
    [Theory]
    [InlineData(0, "Zero bytes")]
    [InlineData(1, "1 byte")]
    [InlineData(999, "999 bytes")]
    [InlineData(1_000, "1 KB")]
    [InlineData(84_200, "84 KB")]
    [InlineData(999_600, "1 MB")]
    [InlineData(2_861_000, "2.9 MB")]
    [InlineData(14_300_000, "14.3 MB")]
    [InlineData(412_000_000, "412 MB")]
    [InlineData(1_500_000_000_000, "1.5 TB")]
    public void SizesUseDecimalUnitsLikeFinder(long bytes, string expected) => Assert.Equal(expected, Formatting.Size(bytes));

    [Fact]
    public void DatesAreRelativeForTodayAndYesterday()
    {
        DateTime now = new(2026, 12, 22, 15, 0, 0);
        Assert.Equal("Today at 9:05 AM", Formatting.Date(new DateTime(2026, 12, 22, 9, 5, 0), now));
        Assert.Equal("Yesterday at 11:30 PM", Formatting.Date(new DateTime(2026, 12, 21, 23, 30, 0), now));
        Assert.Equal("Mar 3, 2026 at 4:01 PM", Formatting.Date(new DateTime(2026, 3, 3, 16, 1, 0), now));
        Assert.Equal("--", Formatting.Date(default, now));
    }

    [Fact]
    public void ItemCounts()
    {
        Assert.Equal("1 item", Formatting.Items(1));
        Assert.Equal("2,000 items", Formatting.Items(2000));
    }
}

public class FileTypeTests
{
    [Fact]
    public void ClassifiesAndDescribesByExtension()
    {
        FileEntry png = new("/x/Photo.PNG", EntryKind.File, 1, default, default);
        Assert.Equal("png", png.Extension);
        Assert.Equal(FileType.Image, png.Type);
        Assert.Equal("PNG Image", FileTypes.Describe(png));
        Assert.True(FileTypes.HasImagePreview(png));

        FileEntry unknown = new("/x/data.xyz", EntryKind.File, 1, default, default);
        Assert.Equal(FileType.Other, unknown.Type);
        Assert.Equal("XYZ File", FileTypes.Describe(unknown));

        FileEntry dotfile = new("/x/.bashrc", EntryKind.File, 1, default, default, isHidden: true);
        Assert.Equal("", dotfile.Extension);
        Assert.True(FileTypes.HasTextPreview(dotfile));

        FileEntry folder = new("/x/archive.v2", EntryKind.Folder, 0, default, default);
        Assert.Equal("", folder.Extension);
        Assert.Equal("Folder", FileTypes.Describe(folder));
        Assert.Equal(folder.Name.Length, folder.StemLength);
        Assert.Equal("Photo".Length, png.StemLength);
    }

    [Fact]
    public void EveryTypeHasAnEmbeddedIcon()
    {
        var names = typeof(Icons).Assembly.GetManifestResourceNames().ToHashSet();
        foreach (FileType type in Enum.GetValues<FileType>())
        {
            Assert.Contains(FileTypes.IconPath(type), names);
        }
        foreach (var field in typeof(Icons).GetFields())
        {
            Assert.Contains((string)field.GetValue(null)!, names);
        }
    }
}

public class NavigationHistoryTests
{
    [Fact]
    public void BackAndForwardWalkTheVisitedFolders()
    {
        NavigationHistory history = new("/a");
        history.Visit("/a/b");
        history.Visit("/a/b/c");
        Assert.True(history.CanGoBack);
        Assert.False(history.CanGoForward);
        Assert.Equal("/a/b", history.GoBack());
        Assert.Equal("/a", history.GoBack());
        Assert.Null(history.GoBack());
        Assert.Equal("/a/b", history.GoForward());

        // A new visit drops the forward history.
        history.Visit("/d");
        Assert.False(history.CanGoForward);
        Assert.Equal("/a/b", history.GoBack());

        // Visiting the current folder again is not a step.
        history.Visit("/a/b/");
        Assert.Equal("/a", history.GoBack());
    }
}

public class FolderModelTests
{
    private static FolderModel Model(params string[] names)
    {
        FolderModel model = new();
        model.SetListing("/x", names.Select(n => n.EndsWith('/')
            ? new FileEntry("/x/" + n.TrimEnd('/'), EntryKind.Folder, 0, default, default)
            : new FileEntry("/x/" + n, EntryKind.File, n.Length, default, default, isHidden: n.StartsWith('.'))));
        return model;
    }

    private static string[] Selected(FolderModel model) => [.. model.SelectedEntries.Select(e => e.Name)];

    [Fact]
    public void ClickReplacesToggleAddsAndShiftExtendsFromTheAnchor()
    {
        FolderModel model = Model("a", "b", "c", "d", "e");
        model.Click(1, SelectGesture.Replace);
        Assert.Equal(["b"], Selected(model));
        model.Click(3, SelectGesture.Toggle);
        Assert.Equal(["b", "d"], Selected(model));
        model.Click(4, SelectGesture.Extend);
        Assert.Equal(["d", "e"], Selected(model));
        model.Click(2, SelectGesture.Extend);
        Assert.Equal(["c", "d"], Selected(model));
        model.Click(3, SelectGesture.Toggle);
        Assert.Equal(["c"], Selected(model));
        model.Click(0, SelectGesture.Replace);
        Assert.Equal(["a"], Selected(model));
    }

    [Fact]
    public void ArrowKeysMoveAndShiftArrowsExtend()
    {
        FolderModel model = Model("a", "b", "c", "d");
        model.MoveCursor(1, CursorMove.Move);
        Assert.Equal(["a"], Selected(model));
        model.MoveCursor(1, CursorMove.Move);
        model.MoveCursor(1, CursorMove.Extend);
        model.MoveCursor(1, CursorMove.Extend);
        Assert.Equal(["b", "c", "d"], Selected(model));
        model.MoveCursor(5, CursorMove.Move);
        Assert.Equal(["d"], Selected(model));
        model.MoveCursor(-10, CursorMove.Move);
        Assert.Equal(["a"], Selected(model));
    }

    [Fact]
    public void UpWithNothingSelectedStartsFromTheEnd()
    {
        FolderModel model = Model("a", "b", "c");
        model.MoveCursor(-1, CursorMove.Move);
        Assert.Equal(["c"], Selected(model));
    }

    [Fact]
    public void FilterHidesNonMatchesAndDropsThemFromTheSelection()
    {
        FolderModel model = Model("Report.pdf", "notes.md", "report-old.pdf");
        model.SelectAll();
        model.SetQuery("REPORT");
        Assert.Equal(["report-old.pdf", "Report.pdf"], model.Visible.Select(e => e.Name));
        Assert.Equal(2, model.SelectedCount);
        model.SetQuery("");
        Assert.Equal(3, model.Visible.Count);
    }

    [Fact]
    public void HiddenItemsShowOnlyWhenAsked()
    {
        FolderModel model = Model(".profile", "a");
        Assert.Equal(["a"], model.Visible.Select(e => e.Name));
        model.SetShowHidden(true);
        Assert.Equal([".profile", "a"], model.Visible.Select(e => e.Name));
    }

    [Fact]
    public void ReloadingTheSameFolderKeepsTheSelectionButANewFolderClearsIt()
    {
        FolderModel model = Model("a", "b", "c");
        model.Click(0, SelectGesture.Replace);
        model.Click(2, SelectGesture.Toggle);
        model.SetListing("/x", model.Entries.Where(e => e.Name != "a").Append(new FileEntry("/x/d", EntryKind.File, 1, default, default)));
        Assert.Equal(["c"], Selected(model));
        Assert.Equal("/x/c", model.CursorPath);
        model.SetListing("/y", [new FileEntry("/y/c", EntryKind.File, 1, default, default)]);
        Assert.Equal(0, model.SelectedCount);
        Assert.Null(model.CursorPath);
    }

    [Fact]
    public void SortingKeepsTheSelectionByPath()
    {
        FolderModel model = Model("a", "bb", "ccc");
        model.Click(0, SelectGesture.Replace);
        model.SetSort(new SortSpec(SortColumn.Name, SortDirection.Descending));
        Assert.Equal(2, model.CursorIndex);
        Assert.Equal(["a"], Selected(model));
    }

    [Fact]
    public void SelectByPrefixPicksTheFirstMatchInDisplayOrder()
    {
        FolderModel model = Model("beta", "Alpha", "alpine/");
        Assert.True(model.SelectByPrefix("al"));
        Assert.Equal(["alpine"], Selected(model));
        Assert.True(model.SelectByPrefix("ALPH"));
        Assert.Equal(["Alpha"], Selected(model));
        Assert.False(model.SelectByPrefix("z"));
        Assert.Equal(["Alpha"], Selected(model));
    }

    [Fact]
    public void ContextClickKeepsASelectionThatContainsTheItem()
    {
        FolderModel model = Model("a", "b", "c");
        model.SelectAll();
        model.ContextClick(1);
        Assert.Equal(3, model.SelectedCount);
        model.Click(0, SelectGesture.Replace);
        model.ContextClick(2);
        Assert.Equal(["c"], Selected(model));
    }
}
