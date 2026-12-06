namespace Fetchshelf.Data.Configuration;

/// <summary>The configuration file settings were read from, and its text as read.</summary>
public sealed record ConfigSource(string Path, string Text);
