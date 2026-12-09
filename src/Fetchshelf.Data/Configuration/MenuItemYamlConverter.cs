using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace Fetchshelf.Data.Configuration;

/// <summary>
/// Reads one item of `menu`: a page key (a string), <c>{ page, label }</c> for a page under another label, or
/// <c>{ section, pages }</c> for a section, whose pages are keys or <c>{ page, label }</c>. Anything else is an error.
/// The keys themselves are checked afterwards (<see cref="ConfigValueValidator.ValidateMenu"/>).
/// </summary>
public sealed class MenuItemYamlConverter : IYamlTypeConverter
{
    public bool Accepts(Type type) => type == typeof(MenuItem);

    public object ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer) => ReadItem(parser, inSection: false);

    private static MenuItem ReadItem(IParser parser, bool inSection)
    {
        if (parser.TryConsume<Scalar>(out var scalar))
        {
            return new MenuPage(scalar.Value);
        }

        if (!parser.TryConsume<MappingStart>(out _))
        {
            throw Error("an item is neither a page name nor a table");
        }

        string? page = null, label = null, section = null;
        List<MenuPage>? pages = null;
        var keys = new List<string>();
        while (!parser.TryConsume<MappingEnd>(out _))
        {
            var key = parser.Consume<Scalar>().Value;
            keys.Add(key);
            switch (key)
            {
                case "page":
                    page = ReadText(parser, key);
                    break;
                case "label":
                    label = ReadText(parser, key);
                    break;
                case "section":
                    section = ReadText(parser, key);
                    break;
                case "pages":
                    pages = ReadPages(parser, section);
                    break;
                default:
                    throw Error($"unknown key \"{key}\" in a table; a page is {{ page, label }}, a section {{ section, pages }}");
            }
        }

        if (keys.Contains("section") || keys.Contains("pages"))
        {
            if (inSection)
            {
                throw Error("a section can't be inside a section");
            }

            if (page is not null || label is not null)
            {
                throw Error($"section {section ?? "without a name"}: a section has only section and pages");
            }

            if (string.IsNullOrWhiteSpace(section))
            {
                throw Error("a section has no name (section = \"...\")");
            }

            return pages is { Count: > 0 } ? new MenuSection(section, pages) : throw Error($"section {section} has no pages");
        }

        if (string.IsNullOrWhiteSpace(page))
        {
            throw Error("a table without page = \"...\"; a page is { page, label }, a section { section, pages }");
        }

        return new MenuPage(page, string.IsNullOrWhiteSpace(label) ? null : label);
    }

    private static List<MenuPage> ReadPages(IParser parser, string? section)
    {
        if (!parser.TryConsume<SequenceStart>(out _))
        {
            throw Error($"section {section ?? "without a name"}: pages must be a list");
        }

        var pages = new List<MenuPage>();
        while (!parser.TryConsume<SequenceEnd>(out _))
        {
            pages.Add((MenuPage)ReadItem(parser, inSection: true));
        }

        return pages;
    }

    private static string ReadText(IParser parser, string key) =>
        parser.TryConsume<Scalar>(out var value) ? value.Value : throw Error($"{key} must be a string");

    private static ConfigurationException Error(string problem) => new($"Invalid configuration: menu: {problem}.");

    public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer) =>
        throw new NotSupportedException("Fetchshelf never writes its own configuration back out as YAML.");
}
