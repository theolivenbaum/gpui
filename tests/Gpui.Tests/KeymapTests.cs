using P = Gpui.KeyBindingContextPredicate;

namespace Gpui.Tests;

/// <summary>Ported from keymap/context.rs and keymap.rs tests, plus window-level dispatch tests.</summary>
public class KeymapTests
{
    private static KeyContext[] Ctx(params string[] contexts) => [.. contexts.Select(KeyContext.Parse)];

    [Fact]
    public void ParsesContexts()
    {
        KeyContext context = KeyContext.Parse("  baz foo   =   bar baz");
        Assert.True(context.Contains("baz"));
        Assert.True(context.TryGet("foo", out string? value) && value == "bar");
        Assert.Equal("baz foo=bar", context.ToString());
    }

    // Upstream f144392 (#950): a character that can't start a key is an error (Rust overflowed its stack).
    [Theory]
    [InlineData("Editor.main")]
    [InlineData("Editor > Pane")]
    [InlineData("extension=c++")]
    [InlineData("!Editor")]
    [InlineData("= visible")]
    public void ParseContextRejectsUnexpectedCharacters(string source) =>
        Assert.Throws<FormatException>(() => KeyContext.Parse(source));

    [Fact]
    public void ParseContextKeepsAKeyWithoutAValue()
    {
        KeyContext context = KeyContext.Parse("mode =");
        Assert.True(context.TryGet("mode", out string? value) && value == "");
    }

    // Port of context.rs `test_context_display`, with upstream a7f939a's (#980) cases for `>`.
    [Fact]
    public void PredicatesFormatAsTextThatParsesBack()
    {
        static P I(string s) => new P.Identifier(s);
        (P Predicate, string Expected)[] cases =
        [
            (I("a"), "a"),
            (new P.Equal("a", "b"), "a == b"),
            (new P.NotEqual("a", "b"), "a != b"),
            (new P.Descendant(I("a"), I("b")), "a > b"),
            (new P.Not(I("a")), "!a"),
            (new P.Not(new P.And(I("a"), I("b"))), "!(a && b)"),
            (new P.Not(new P.Or(I("a"), I("b"))), "!(a || b)"),
            (new P.And(I("a"), I("b")), "a && b"),
            (new P.And(new P.And(I("a"), I("b")), I("c")), "a && b && c"),
            (new P.Or(I("a"), I("b")), "a || b"),
            (new P.Or(new P.Or(I("a"), I("b")), I("c")), "a || b || c"),
            (new P.Or(I("a"), new P.And(I("b"), I("c"))), "a || (b && c)"),
            (new P.And(new P.And(new P.And(I("a"), new P.Equal("b", "c")), new P.Not(new P.Descendant(I("d"), I("e")))), new P.Equal("f", "g")),
                "a && b == c && !(d > e) && f == g"),
            (new P.And(new P.And(I("a"), new P.Or(I("b"), I("c"))), I("d")), "a && (b || c) && d"),
            (new P.Or(new P.Or(I("a"), new P.And(I("b"), I("c"))), I("d")), "a || (b && c) || d"),
            (new P.And(new P.Descendant(I("a"), I("b")), I("c")), "(a > b) && c"),
            (new P.Or(I("a"), new P.Descendant(I("b"), I("c"))), "a || (b > c)"),
            (new P.Descendant(new P.Descendant(I("a"), I("b")), I("c")), "a > b > c"),
            (new P.Descendant(I("a"), new P.Descendant(I("b"), I("c"))), "a > (b > c)"),
        ];
        foreach ((P predicate, string expected) in cases)
        {
            string actual = predicate.ToString();
            Assert.Equal(expected, actual);
            Assert.Equal(predicate, P.Parse(actual));
        }
    }

    // Upstream f7f7955 (#981): keystroke.rs `parses_dash_as_a_key` and `rejects_a_dash_after_the_key`.
    [Theory]
    [InlineData("-", Modifiers.None)]
    [InlineData("ctrl--", Modifiers.Control)]
    [InlineData("ctrl-shift--", Modifiers.Control | Modifiers.Shift)]
    public void ParsesDashAsAKey(string source, Modifiers modifiers)
    {
        Keystroke keystroke = Keystroke.Parse(source);
        Assert.Equal("-", keystroke.Key);
        Assert.Equal(modifiers, keystroke.Modifiers);
    }

    [Theory]
    [InlineData("a-")]
    [InlineData("ctrl-k-")]
    [InlineData("ctrl-k--")]
    [InlineData("enter-")]
    public void RejectsADashAfterTheKey(string source) => Assert.False(Keystroke.TryParse(source, out _));

    [Fact]
    public void ParsesPredicates()
    {
        Assert.Equal(new P.Identifier("abc12"), P.Parse("abc12"));
        Assert.Equal(new P.Not(new P.Not(new P.Identifier("abc"))), P.Parse(" ! ! abc"));
        Assert.Equal(new P.Equal("a", "b"), P.Parse("a == b"));
        Assert.Equal(new P.NotEqual("c", "d"), P.Parse("c!=d"));
        Assert.Throws<FormatException>(() => P.Parse("c == !d"));
        Assert.Equal(new P.Or(new P.Identifier("a"), new P.Identifier("b")), P.Parse("a || b"));
        Assert.Equal(new P.Or(new P.Identifier("a"), new P.And(new P.Not(new P.Identifier("b")), new P.Identifier("c"))), P.Parse("a || !b && c"));
        Assert.Equal(
            new P.Or(new P.And(new P.Identifier("a"), new P.Identifier("b")), new P.And(new P.Identifier("c"), new P.Identifier("d"))),
            P.Parse("a && b || c&&d"));
        Assert.Equal(
            new P.And(new P.Identifier("a"), new P.Or(new P.Equal("b", "c"), new P.NotEqual("d", "e"))),
            P.Parse("a && (b == c || d != e)"));
        Assert.Equal(new P.Or(new P.Identifier("a"), new P.Identifier("b")), P.Parse(" ( a || b ) "));
    }

    [Fact]
    public void ChildOperator()
    {
        P predicate = P.Parse("parent > child");
        Assert.True(predicate.Eval(Ctx("parent", "child")));
        Assert.True(predicate.Eval(Ctx("grandparent", "parent", "child")));
        Assert.False(predicate.Eval(Ctx("other", "child")));
        Assert.True(predicate.Eval(Ctx("parent", "other", "child")));
        Assert.False(predicate.Eval(Ctx()));
        Assert.False(predicate.Eval(Ctx("child")));
        Assert.False(predicate.Eval(Ctx("parent")));
        P zany = P.Parse("child > child");
        Assert.False(zany.Eval(Ctx("child")));
        Assert.True(zany.Eval(Ctx("child", "child")));
    }

    [Fact]
    public void NotOperator()
    {
        P not = P.Parse("!editor");
        Assert.True(not.Eval(Ctx("workspace")));
        Assert.False(not.Eval(Ctx("editor")));
        Assert.False(not.Eval(Ctx("editor", "workspace")));
        Assert.False(not.Eval(Ctx("workspace", "editor")));
        Assert.True(P.Parse("!editor && workspace").Eval(Ctx("workspace")));
        Assert.False(P.Parse("!editor && workspace").Eval(Ctx("editor", "workspace")));
        Assert.False(P.Parse("!(mode == full)").Eval(Ctx("mode=full")));
        Assert.True(P.Parse("!(mode == full)").Eval(Ctx("mode=partial")));
        P notDescendant = P.Parse("!(parent > child)");
        Assert.True(notDescendant.Eval(Ctx("parent")));
        Assert.True(notDescendant.Eval(Ctx("child")));
        Assert.False(notDescendant.Eval(Ctx("parent", "child")));
        P parentNotChild = P.Parse("parent > !child");
        Assert.False(parentNotChild.Eval(Ctx("parent")));
        Assert.False(parentNotChild.Eval(Ctx("child")));
        Assert.False(parentNotChild.Eval(Ctx("parent", "child")));
        Assert.True(P.Parse("!!editor").Eval(Ctx("editor")));
        KeyContext[] wpe = Ctx("Workspace", "Pane", "Editor");
        Assert.False(P.Parse("Pane > (Pane > Editor)").Eval(wpe));
        Assert.True(P.Parse("Workspace > Pane > Editor").Eval(wpe));
        Assert.False(P.Parse("(Pane > Pane) > Editor").Eval(wpe));
    }

    private sealed record A : IAction;
    private sealed record B : IAction;

    [Fact]
    public void DeeperContextWinsAndNoActionDisables()
    {
        var keymap = new Keymap();
        keymap.Add(KeyBinding.Create("ctrl-a", new A(), "Workspace"), KeyBinding.Create("ctrl-a", new B(), "Editor"));
        KeyContext[] contexts = Ctx("Workspace", "Editor");
        Assert.IsType<B>(keymap.Match(Keystroke.Parse("ctrl-a"), contexts));
        Assert.IsType<A>(keymap.Match(Keystroke.Parse("ctrl-a"), Ctx("Workspace")));

        keymap.Add(KeyBinding.Create("ctrl-a", null, "Editor"));
        Assert.Null(keymap.Match(Keystroke.Parse("ctrl-a"), contexts));
        Assert.IsType<A>(keymap.Match(Keystroke.Parse("ctrl-a"), Ctx("Workspace")));
    }

    [Fact]
    public void SequencesArePendingUntilComplete()
    {
        var keymap = new Keymap();
        keymap.Add(KeyBinding.Create("ctrl-k ctrl-c", new A()));
        KeymapMatch first = keymap.BindingsForInput([Keystroke.Parse("ctrl-k")], []);
        Assert.True(first.Pending);
        Assert.Empty(first.Bindings);
        KeymapMatch both = keymap.BindingsForInput([Keystroke.Parse("ctrl-k"), Keystroke.Parse("ctrl-c")], []);
        Assert.False(both.Pending);
        Assert.IsType<A>(Assert.Single(both.Bindings).Action);
    }

    [Fact]
    public void TypedCharacterMatchesShiftedBinding()
    {
        var typed = new Keystroke(Modifiers.Shift, "/", "?");
        Assert.True(typed.Matches(Keystroke.Parse("?")));
        Assert.False(new Keystroke(Modifiers.Control, "/", "?").Matches(Keystroke.Parse("?")));
    }

    // Port of Rust's typed_characters_match_bindings_without_the_modifiers_that_produced_them (53ff7df).
    [Theory]
    // Option or Alt types a character.
    [InlineData(Modifiers.Alt, "s", "ß", "ß", true)]
    // AltGr is reported as ctrl-alt.
    [InlineData(Modifiers.Control | Modifiers.Alt, "q", "@", "@", true)]
    [InlineData(Modifiers.Control | Modifiers.Alt, "q", "@", "ctrl-@", false)]
    [InlineData(Modifiers.Control | Modifiers.Alt, "q", "@", "ctrl-alt-q", true)]
    // Without Alt, Control is part of the shortcut.
    [InlineData(Modifiers.Control, ";", "ö", "ctrl-ö", true)]
    [InlineData(Modifiers.Control, ";", "ö", "ö", false)]
    [InlineData(Modifiers.Control, ";", "ö", "ctrl-;", true)]
    [InlineData(Modifiers.Platform, ";", "ö", "cmd-ö", true)]
    [InlineData(Modifiers.Platform, ";", "ö", "ö", false)]
    public void TypedCharactersMatchBindingsWithoutTheModifiersThatProducedThem(Modifiers modifiers, string key, string keyChar, string binding, bool matches)
    {
        Assert.Equal(matches, new Keystroke(modifiers, key, keyChar).Matches(Keystroke.Parse(binding)));
    }

    // ---- Window dispatch ----------------------------------------------------------------

    private sealed class Field : IRender<Field>, IEntityInputHandler<Field>
    {
        public readonly FocusHandle Focus = new();
        public string Text = "";
        public readonly List<string> Actions = [];

        public IIntoElement Render(Window window, Context<Field> cx) =>
            Div().WithId("field").TrackFocus(Focus).KeyContext("Editor mode=full").Size(Px(100))
                .OnAction<A>((_, _, app) => cx.Entity.Update(app, (f, _) => f.Actions.Add("A")))
                .Child(new Canvas((bounds, w, app) => w.HandleInput(Focus, new ElementInputHandler<Field>(cx.Entity, bounds))).Size(Px(10)));

        public string? TextForRange(Range range, out Range? adjustedRange, Window window, Context<Field> cx)
        {
            adjustedRange = null;
            return Text[range];
        }

        public Utf16Selection? SelectedTextRange(bool ignoreDisabledInput, Window window, Context<Field> cx) => new(new Range(Text.Length, Text.Length), false);
        public Range? MarkedTextRange(Window window, Context<Field> cx) => null;
        public void UnmarkText(Window window, Context<Field> cx) { }
        public void ReplaceTextInRange(Range? range, string text, Window window, Context<Field> cx) => Text += text;
        public void ReplaceAndMarkTextInRange(Range? range, string newText, Range? newSelectedRange, Window window, Context<Field> cx) => Text += newText;
        public Bounds<Pixels>? BoundsForRange(Range rangeUtf16, Bounds<Pixels> elementBounds, Window window, Context<Field> cx) => elementBounds;
        public int? CharacterIndexForPoint(Point<Pixels> point, Window window, Context<Field> cx) => 0;
    }

    [Fact]
    public void MultiKeystrokeBindingDispatchesOnCompletionAndTimesOut()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Field()));
        cx.Update(app => app.BindKeys(KeyBinding.Create("ctrl-k ctrl-c", new A(), "Editor && mode == full")));
        window.SimulateClick(new Point<Pixels>(50, 50));

        window.SimulateKeystrokes("ctrl-k");
        Assert.Single(window.Window.PendingKeystrokes);
        window.SimulateKeystrokes("ctrl-c");
        Assert.Equal(["A"], cx.Update(app => window.RootView.Read(app).Actions));
        Assert.Empty(window.Window.PendingKeystrokes);

        // A lone prefix is dropped after the timeout (virtual time).
        window.SimulateKeystrokes("ctrl-k");
        cx.AdvanceClock(Window.PendingKeystrokeTimeout);
        Assert.Empty(window.Window.PendingKeystrokes);
    }

    [Fact]
    public void UnboundCharactersAreTypedIntoTheFocusedInput()
    {
        var cx = new TestAppContext(0);
        var window = cx.OpenWindow((_, app) => app.New(() => new Field()));
        window.SimulateClick(new Point<Pixels>(50, 50));
        foreach (char c in "hi!")
        {
            var keystroke = new Keystroke(c == '!' ? Modifiers.Shift : Modifiers.None, c == '!' ? "1" : c.ToString(), c.ToString());
            window.SimulateInput(new KeyDownEvent(keystroke));
        }
        window.SimulateInput(new KeyDownEvent(new Keystroke(Modifiers.Control, "x", "x")));
        Assert.Equal("hi!", cx.Update(app => window.RootView.Read(app).Text));
        Assert.NotNull(window.PlatformWindow.InputHandler);
    }
}
