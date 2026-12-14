namespace CSweet.Contracts.Plugins;

/// <summary>Versioned presentation capabilities. These never grant access to the underlying artifacts.</summary>
public sealed record PluginDocumentTools
{
    public const string Runtime = "document-tools.v1";
    public IReadOnlyList<DocumentViewDeclaration> Provides { get; init; } = [];
    public IReadOnlyList<string> Requires { get; init; } = [];
    public IReadOnlyList<string> Optional { get; init; } = [];
}

/// <summary>Native views over ordered Markdown sections. Labels are plain text, never markup or code.</summary>
public sealed record DocumentViewDeclaration(
    string Capability, string DocumentType, string Title, string Layout, string ItemLabel, int HeadingLevel);

public sealed record InstalledDocumentView(string PluginId, string PluginName, DocumentViewDeclaration View);

/// <summary>Data-only .csdt upload. No executable entrypoint, network rules or platform permissions.</summary>
public sealed record DocumentToolPackage(
    string Format, string Id, string Name, string Version, PluginPublisher Publisher,
    IReadOnlyList<DocumentViewDeclaration> Views);
