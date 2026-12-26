using System.Xml.Linq;
using Gpui.Platform.Windows.Notifications;

namespace Gpui.Platform.Windows.Tests;

public sealed class ToastTests
{
    [Fact]
    public void ToastDocumentMatchesRustsDom()
    {
        var notification = new SystemNotification("thread-1", "Finished", "Ready for input", [new("open", "Open"), new("later", "Later")]);
        Assert.Equal(
            "<toast><visual><binding template=\"ToastGeneric\"><text>Finished</text><text>Ready for input</text></binding></visual>"
            + "<actions><action content=\"Open\" arguments=\"open\"/><action content=\"Later\" arguments=\"later\"/></actions>"
            + "<audio silent=\"true\"/></toast>",
            ToastXml.Build(notification));
    }

    [Fact]
    public void ToastsWithoutActionsHaveNoActionsElement()
    {
        string xml = ToastXml.Build(new SystemNotification("t", "Title", "Body", []));
        Assert.DoesNotContain("<actions>", xml, StringComparison.Ordinal);
        Assert.EndsWith("</visual><audio silent=\"true\"/></toast>", xml, StringComparison.Ordinal);
    }

    [Fact]
    public void TextAndAttributesAreEscapedAndRoundTripThroughAnXmlParser()
    {
        const string title = "Tom & Jerry <say> \"hi\" 'there'";
        const string body = "line 1\nline 2\ttab \U0001F600 emoji";
        const string label = "Reply \"now\" & <then>";
        const string id = "id\nwith\tbreaks & \"quotes\"";
        var notification = new SystemNotification("t", title, body, [new(id, label)]);

        XDocument document = XDocument.Parse(ToastXml.Build(notification));

        XElement[] texts = [.. document.Descendants("text")];
        Assert.Equal(title, texts[0].Value);
        Assert.Equal(body, texts[1].Value);
        XElement action = document.Descendants("action").Single();
        Assert.Equal(label, action.Attribute("content")!.Value);
        // Line breaks and tabs in attributes survive attribute-value normalization as references.
        Assert.Equal(id, action.Attribute("arguments")!.Value);
    }

    [Fact]
    public void CharactersXmlCannotHoldAreDropped()
    {
        string xml = ToastXml.Build(new SystemNotification("t", "a\u0001b\uFFFEc\uD800d", "", []));
        Assert.Equal("abcd", XDocument.Parse(xml).Descendants("text").First().Value);
    }

    [Fact]
    public void TagsAreSixteenHexDigitsAndStable()
    {
        string tag = ToastXml.Tag(new string('x', 500));
        Assert.Matches("^[0-9a-f]{16}$", tag);
        Assert.Equal(tag, ToastXml.Tag(new string('x', 500)));
        Assert.NotEqual(ToastXml.Tag("thread-1"), ToastXml.Tag("thread-2"));
        // FNV-1a's offset basis for the empty string.
        Assert.Equal("cbf29ce484222325", ToastXml.Tag(""));
    }

    [Fact]
    public void ActivatedHandlerIidIsDerivedFromItsSignature()
    {
        // TypedEventHandler<ToastNotification, IInspectable>, as the Windows SDK's projections compute it.
        Assert.Equal(new Guid("ab54de2d-97d9-5528-b6ad-105afe156530"), ToastXml.ParameterizedInterfaceId(ToastXml.ActivatedHandlerSignature));
        // A well-known one to check the algorithm: IVector<String> is {98b9acc1-4b56-532e-ac73-03d5291cca90}.
        Assert.Equal(new Guid("98b9acc1-4b56-532e-ac73-03d5291cca90"), ToastXml.ParameterizedInterfaceId("pinterface({913337e9-11a1-4345-a3a2-4e7f956e222d};string)"));
    }

    [Fact]
    public void AppUserModelIdIsRegisteredUnderTheCurrentUsersClasses() =>
        Assert.Equal(@"Software\Classes\AppUserModelId\dev.gpui.Sample", ToastXml.AppUserModelIdKey("dev.gpui.Sample"));
}
