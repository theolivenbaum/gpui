namespace Gpui.Platform.Android.Ime;

/// <summary>
/// The <c>EditorInfo</c> an input method gets for the focused text input: <c>inputType</c> and <c>imeOptions</c> (the
/// values of <c>InputType.*</c> and <c>EditorInfo.IME_*</c>) for its <see cref="TextInputConfiguration"/>.
/// </summary>
public readonly record struct EditorAttributes(int InputType, int ImeOptions)
{
    public const int TypeClassText = 0x1;
    public const int FlagCapCharacters = 0x1000;
    public const int FlagCapWords = 0x2000;
    public const int FlagCapSentences = 0x4000;
    public const int FlagAutoCorrect = 0x8000;
    public const int FlagMultiLine = 0x20000;
    public const int FlagNoSuggestions = 0x80000;

    public const int ActionUnspecified = 0;
    public const int ActionGo = 2;
    public const int ActionSearch = 3;
    public const int ActionSend = 4;
    public const int ActionNext = 5;
    public const int ActionDone = 6;
    public const int ActionPrevious = 7;
    public const int ImeFlagNoFullscreen = 0x2000000;
    public const int ImeFlagNoExtractUi = 0x10000000;

    public static EditorAttributes For(TextInputConfiguration configuration)
    {
        int type = TypeClassText | configuration.Autocapitalize switch
        {
            Autocapitalize.None => 0,
            Autocapitalize.Words => FlagCapWords,
            Autocapitalize.Sentences => FlagCapSentences,
            Autocapitalize.Characters => FlagCapCharacters,
        };
        if (configuration.Autocorrect)
        {
            type |= FlagAutoCorrect;
        }
        if (!configuration.Suggestions)
        {
            type |= FlagNoSuggestions;
        }
        int action = configuration.InputAction switch
        {
            TextInputAction.Unspecified or TextInputAction.Enter => ActionUnspecified,
            TextInputAction.Done => ActionDone,
            TextInputAction.Go => ActionGo,
            TextInputAction.Next => ActionNext,
            TextInputAction.Previous => ActionPrevious,
            TextInputAction.Search => ActionSearch,
            TextInputAction.Send => ActionSend,
        };
        // The enter key inserts a line break: the input method commits "\n" instead of showing an action.
        if (configuration.InputAction == TextInputAction.Enter)
        {
            type |= FlagMultiLine;
        }
        // GPUI draws the field; the input method's full-screen extract view would hide it.
        return new EditorAttributes(type, action | ImeFlagNoFullscreen | ImeFlagNoExtractUi);
    }
}
