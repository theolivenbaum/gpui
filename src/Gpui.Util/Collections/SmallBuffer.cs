using System.Runtime.CompilerServices;

namespace Gpui.Util.Collections;

/// <summary>Eight inline elements, for <c>SmallVec&lt;[T; 8]&gt;</c>-style storage.</summary>
[InlineArray(8)]
public struct Inline8<T>
{
    private T _element0;
}

/// <summary>Four inline elements.</summary>
[InlineArray(4)]
public struct Inline4<T>
{
    private T _element0;
}
