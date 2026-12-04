using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace SharpEngine.UI;

// Nest names within a shared column; containers never inset their value column.
internal static class UiPropertyRows
{
    internal static string Indent(string Markup)
    {
        if (Markup.Length == 0)
        {
            return Markup;
        }
        var Output = new StringBuilder(Markup.Length);
        using var Reader = XmlReader.Create(new StringReader(Markup), new XmlReaderSettings
        {
            ConformanceLevel = ConformanceLevel.Fragment,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreWhitespace = true,
        });
        using var Writer = XmlWriter.Create(Output, new XmlWriterSettings
        {
            ConformanceLevel = ConformanceLevel.Fragment,
            OmitXmlDeclaration = true,
            NewLineHandling = NewLineHandling.Entitize,
        });
        Reader.Read();
        while (!Reader.EOF)
        {
            if (Reader.NodeType == XmlNodeType.Element)
            {
                var IsName = Reader.GetAttribute("class")?.Split(' ').Contains("se-property-name") == true;
                var Empty = Reader.IsEmptyElement;
                Writer.WriteStartElement(Reader.Prefix, Reader.LocalName, Reader.NamespaceURI);
                if (IsName)
                {
                    var Depth = int.Parse(Reader.GetAttribute("data-property-depth") ?? "0", CultureInfo.InvariantCulture) + 1;
                    while (Reader.MoveToNextAttribute())
                    {
                        if (Reader.Name is not "data-property-depth" and not "style")
                        {
                            Writer.WriteAttributeString(Reader.Prefix, Reader.LocalName, Reader.NamespaceURI, Reader.Value);
                        }
                    }
                    Reader.MoveToElement();
                    Writer.WriteAttributeString("data-property-depth", Depth.ToString(CultureInfo.InvariantCulture));
                    Writer.WriteAttributeString("style", "padding-left:" + (8 + Depth * 12).ToString(CultureInfo.InvariantCulture) + "px;");
                }
                else
                {
                    Writer.WriteAttributes(Reader, false);
                }
                if (Empty)
                {
                    Writer.WriteEndElement();
                }
                Reader.Read();
                continue;
            }
            if (Reader.NodeType == XmlNodeType.EndElement)
            {
                Writer.WriteFullEndElement();
                Reader.Read();
                continue;
            }
            Writer.WriteNode(Reader, false);
        }
        Writer.Flush();
        return Output.ToString();
    }

    internal static string DisableMarkup(string Markup, bool Disabled)
    {
        if (!Disabled || Markup.Length == 0)
        {
            return Markup;
        }
        var Root = XElement.Parse("<div>" + Markup + "</div>");
        foreach (var Element in Root.Descendants())
        {
            if (Element.Attribute("data-value-view")?.Value is "true" or "order")
            {
                continue;
            }
            if (Element.Attribute("data-color-picker") is not null)
            {
                Element.SetAttributeValue("data-color-readonly", "true");
                Element.SetAttributeValue("data-color-prefix", string.Empty);
            }
            if (Element.Name.LocalName is "input" or "select" or "textarea" or "button")
            {
                Element.SetAttributeValue("disabled", "disabled");
                Element.SetAttributeValue("aria-disabled", "true");
                Element.SetAttributeValue("tabindex", "-1");
                foreach (var Name in new[]
                {
                    "action", "data-change-action", "data-value-commit", "data-color-command",
                })
                {
                    Element.Attribute(Name)?.Remove();
                }
                var IsCollectionCommand = Element.Name.LocalName == "button" &&
                    Element.Attribute("class")?.Value.Split(' ').Contains("se-collection-command") == true;
                if (IsCollectionCommand)
                {
                    Element.SetAttributeValue("data-action", string.Empty);
                }
                else
                {
                    Element.Attribute("data-action")?.Remove();
                }
            }
        }
        return string.Concat(Root.Nodes().Select(Node => Node.ToString(SaveOptions.DisableFormatting)));
    }
}
