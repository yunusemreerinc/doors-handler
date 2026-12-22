using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DoorsHandler.Core;

/// <summary>
/// Progress of a multi-module export: module <see cref="Index"/> (1-based) of <see cref="Total"/>,
/// either reading its objects or (when <see cref="Figures"/> is set) saving its figures.
/// </summary>
public sealed record ModuleExportProgress(int Index, int Total, string ModuleFullName, bool Figures = false, bool Links = false);

/// <summary>A figure saved during the export.</summary>
/// <param name="AbsoluteNumber">The object the figure belongs to.</param>
/// <param name="Index">1-based position among the object's OLE objects; 0 for a picture object.</param>
/// <param name="Kind"><c>ole</c> or <c>picture</c>.</param>
/// <param name="Path">Path relative to the JSON file, with forward slashes.</param>
public sealed record ExportedFigure(int AbsoluteNumber, int Index, string Kind, string Path);

/// <summary>Outcome for one module: either its content or the error that prevented reading it.</summary>
public sealed record ModuleExportResult(DoorsItem Module, DoorsModuleContent? Content, Exception? Error)
{
    public bool Succeeded => Content is not null;

    /// <summary>Figures saved for this module (empty when figures were not exported).</summary>
    public IReadOnlyList<ExportedFigure> Figures { get; init; } = [];

    /// <summary>Problems with this module's figures; the module's objects are exported regardless.</summary>
    public IReadOnlyList<string> FigureWarnings { get; init; } = [];

    /// <summary>The links of this module's objects; null when links were not read.</summary>
    public IReadOnlyList<DoorsLink>? Links { get; init; }

    /// <summary>Problems reading this module's links; the module's objects are exported regardless.</summary>
    public IReadOnlyList<string> LinkWarnings { get; init; } = [];
}

/// <summary>
/// Where figures are saved: a folder next to the JSON file named <c>&lt;json name&gt;_figures</c>,
/// with one sub-folder per module.
/// </summary>
public sealed class FigureExportOptions
{
    /// <summary>Marks a folder as created by this app, so a later export may safely replace it.</summary>
    public const string MarkerFileName = ".doors-handler-figures";

    private readonly HashSet<string> _moduleFolders = new(StringComparer.OrdinalIgnoreCase);

    public FigureExportOptions(string rootDirectory, string relativeRoot, Func<string, string>? convertToPng = null)
    {
        RootDirectory = rootDirectory;
        RelativeRoot = relativeRoot;
        ConvertToPng = convertToPng;
    }

    /// <summary>Absolute path of the figures folder.</summary>
    public string RootDirectory { get; }

    /// <summary>The figures folder's name, as referenced from the JSON file.</summary>
    public string RelativeRoot { get; }

    /// <summary>
    /// Converts a saved BMP file to PNG and returns the new file's path (deleting the BMP).
    /// When null, BMP files are kept as they are.
    /// </summary>
    public Func<string, string>? ConvertToPng { get; }

    /// <summary>
    /// Creates the figures folder for <paramref name="jsonPath"/>. A folder left by an earlier export
    /// with the same name is replaced; a folder with that name created by anything else is left
    /// alone and a numbered name is used instead.
    /// </summary>
    public static FigureExportOptions ForJsonFile(string jsonPath, Func<string, string>? convertToPng = null)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(jsonPath))!;
        var baseName = Path.GetFileNameWithoutExtension(jsonPath) + "_figures";
        var name = baseName;
        for (var n = 2; Directory.Exists(Path.Combine(directory, name)) && !IsOurs(Path.Combine(directory, name)); n++)
        {
            name = $"{baseName} ({n})";
        }

        var root = Path.Combine(directory, name);
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, MarkerFileName),
            "Figures exported by DOORS Handler. This folder is replaced when the same JSON file is exported again.");
        return new FigureExportOptions(root, name, convertToPng);
    }

    /// <summary>Removes the figures folder (e.g. when the export was cancelled or saved no figures).</summary>
    public void DeleteFolder()
    {
        try
        {
            if (Directory.Exists(RootDirectory) && IsOurs(RootDirectory))
            {
                Directory.Delete(RootDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A file may be open in another program; leaving the folder behind is harmless.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    internal (string Name, string FullPath) CreateModuleFolder(string moduleName)
    {
        var safe = string.Join("_", moduleName.Split(Path.GetInvalidFileNameChars().Concat(['/', '\\']).ToArray(),
            StringSplitOptions.RemoveEmptyEntries)).Trim().TrimEnd('.');
        if (safe.Length == 0) safe = "module";

        var name = safe;
        for (var n = 2; !_moduleFolders.Add(name); n++)
        {
            name = $"{safe} ({n})";
        }

        var fullPath = Path.Combine(RootDirectory, name);
        Directory.CreateDirectory(fullPath);
        return (name, fullPath);
    }

    private static bool IsOurs(string directory) => File.Exists(Path.Combine(directory, MarkerFileName));
}

/// <summary>Reads the contents of formal modules from DOORS and writes them as JSON.</summary>
public static class ModuleJsonExporter
{
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Keep non-ASCII text readable in the file instead of \uXXXX escapes.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Reads each formal module in <paramref name="modules"/> and, when <paramref name="figures"/> is
    /// given, saves its figures; with <paramref name="includeLinks"/> also reads its links (opening
    /// linked modules read-only). A module that cannot be read is recorded with its error and the export
    /// continues; figure and link problems only add warnings. Cancellation and a lost DOORS connection
    /// stop the whole export.
    /// </summary>
    public static async Task<IReadOnlyList<ModuleExportResult>> ReadModulesAsync(
        IDoorsClient client,
        IReadOnlyList<DoorsItem> modules,
        IProgress<ModuleExportProgress>? progress = null,
        CancellationToken cancellationToken = default,
        FigureExportOptions? figures = null,
        bool includeLinks = false)
    {
        var results = new List<ModuleExportResult>(modules.Count);
        var figuresSupported = figures is not null;
        var linksSupported = includeLinks;
        for (var i = 0; i < modules.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var module = modules[i];
            progress?.Report(new ModuleExportProgress(i + 1, modules.Count, module.FullName));
            DoorsModuleContent content;
            try
            {
                content = await client.ReadModuleAsync(module.FullName, cancellationToken).ConfigureAwait(false);
            }
            catch (DoorsException ex) when (ex.Kind != DoorsErrorKind.ConnectionLost)
            {
                results.Add(new ModuleExportResult(module, null, ex));
                continue;
            }

            var result = new ModuleExportResult(module, content, null);
            if (figuresSupported)
            {
                progress?.Report(new ModuleExportProgress(i + 1, modules.Count, module.FullName, Figures: true));
                var (saved, warnings, supported) = await ExportFiguresAsync(client, module, figures!, cancellationToken)
                    .ConfigureAwait(false);
                figuresSupported = supported;
                result = result with { Figures = saved, FigureWarnings = warnings };
            }

            if (includeLinks)
            {
                if (linksSupported)
                {
                    progress?.Report(new ModuleExportProgress(i + 1, modules.Count, module.FullName, Links: true));
                    try
                    {
                        var links = await client.ReadLinksAsync(module.FullName, openLinkedModules: true, cancellationToken)
                            .ConfigureAwait(false);
                        result = result with { Links = links.Links, LinkWarnings = links.Warnings };
                    }
                    catch (DoorsException ex) when (ex.Kind == DoorsErrorKind.LinksNotSupported)
                    {
                        // Same answer for every module: report once and stop trying.
                        linksSupported = false;
                        result = result with { LinkWarnings = [$"Links were not read: {ex.Message}"] };
                    }
                    catch (DoorsException ex) when (ex.Kind != DoorsErrorKind.ConnectionLost)
                    {
                        result = result with { LinkWarnings = [$"Links could not be read: {ex.Message}"] };
                    }
                }
            }

            results.Add(result);
        }

        return results;
    }

    private static async Task<(IReadOnlyList<ExportedFigure> Figures, IReadOnlyList<string> Warnings, bool Supported)> ExportFiguresAsync(
        IDoorsClient client, DoorsItem module, FigureExportOptions options, CancellationToken cancellationToken)
    {
        var (folderName, folder) = options.CreateModuleFolder(module.Name);
        var figures = new List<ExportedFigure>();
        var warnings = new List<string>();
        var supported = true;
        try
        {
            var export = await client.ExportFiguresAsync(module.FullName, folder, cancellationToken).ConfigureAwait(false);
            warnings.AddRange(export.Warnings);
            foreach (var figure in export.Figures)
            {
                var path = Path.Combine(folder, figure.FileName);
                // DOORS reports success per figure, but the file on disk is what counts.
                if (!File.Exists(path) || new FileInfo(path).Length == 0)
                {
                    warnings.Add($"A figure in object {figure.AbsoluteNumber} was reported as saved, but its file is missing or empty.");
                    continue;
                }

                path = TryConvertToPng(path, options, figure, warnings);
                figures.Add(new ExportedFigure(figure.AbsoluteNumber, figure.Index, figure.Kind,
                    $"{options.RelativeRoot}/{folderName}/{Path.GetFileName(path)}"));
            }
        }
        catch (DoorsException ex) when (ex.Kind == DoorsErrorKind.FiguresNotSupported)
        {
            // Same answer for every module: report once and stop trying.
            supported = false;
            warnings.Add($"Figures were not exported: {ex.Message}");
        }
        catch (DoorsException ex) when (ex.Kind != DoorsErrorKind.ConnectionLost)
        {
            warnings.Add($"Figures could not be exported: {ex.Message}");
        }

        if (figures.Count == 0 && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
        }

        return (figures, warnings, supported);
    }

    private static string TryConvertToPng(string path, FigureExportOptions options, DoorsFigure figure, List<string> warnings)
    {
        if (options.ConvertToPng is null || !path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase)) return path;
        try
        {
            return options.ConvertToPng(path);
        }
        catch (Exception ex)
        {
            warnings.Add($"A figure in object {figure.AbsoluteNumber} could not be converted to PNG and was kept as BMP: {ex.Message}");
            return path;
        }
    }

    /// <param name="results">The modules to write.</param>
    /// <param name="session">The DOORS session, for the file header.</param>
    /// <param name="exportedAt">Export time, for the file header.</param>
    /// <param name="figuresFolder">The figures folder relative to the JSON file, if figures were saved.</param>
    public static string ToJson(
        IEnumerable<ModuleExportResult> results,
        DoorsSessionInfo? session,
        DateTimeOffset exportedAt,
        string? figuresFolder = null)
    {
        var document = new ExportDocument(
            FormatVersion,
            exportedAt,
            session?.DatabaseName,
            session?.UserName,
            session?.Version,
            figuresFolder,
            results.Select(ToModule).ToList());
        return JsonSerializer.Serialize(document, JsonOptions);
    }

    public static async Task WriteAsync(
        string path,
        IEnumerable<ModuleExportResult> results,
        DoorsSessionInfo? session,
        DateTimeOffset exportedAt,
        CancellationToken cancellationToken = default,
        string? figuresFolder = null)
    {
        var json = ToJson(results, session, exportedAt, figuresFolder);
        await File.WriteAllTextAsync(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken)
            .ConfigureAwait(false);
    }

    private static ExportModule ToModule(ModuleExportResult result)
    {
        var item = result.Module;
        if (result.Content is not { } content)
        {
            return new ExportModule(item.Name, item.FullName, item.UniqueId, NullIfEmpty(item.Description),
                Error: result.Error?.Message ?? "Unknown error", null, null, null, null);
        }

        var figuresByObject = result.Figures.ToLookup(f => f.AbsoluteNumber);
        var linksByObject = (result.Links ?? []).ToLookup(l => l.AbsoluteNumber);
        var warnings = content.Warnings.Concat(result.FigureWarnings).Concat(result.LinkWarnings).ToList();
        return new ExportModule(
            content.Name.Length > 0 ? content.Name : item.Name,
            content.FullName.Length > 0 ? content.FullName : item.FullName,
            item.UniqueId,
            NullIfEmpty(content.Description),
            Error: null,
            warnings.Count > 0 ? warnings : null,
            content.AttributeDefinitions,
            content.Objects.Count,
            content.Objects.Select(o => new ExportObject(
                o.AbsoluteNumber,
                o.Identifier,
                o.Level,
                o.ParentAbsoluteNumber,
                o.Heading,
                o.Text,
                o.CreatedBy,
                o.CreatedOn,
                o.LastModifiedBy,
                o.LastModifiedOn,
                o.Attributes,
                figuresByObject.Contains(o.AbsoluteNumber)
                    ? figuresByObject[o.AbsoluteNumber].Select(f => new ExportFigure(f.Kind, f.Index, f.Path)).ToList()
                    : null,
                linksByObject.Contains(o.AbsoluteNumber)
                    ? linksByObject[o.AbsoluteNumber].Select(l => new ExportLink(
                        l.Direction == DoorsLinkDirection.Outgoing ? "out" : "in",
                        NullIfEmpty(l.LinkModule),
                        l.OtherModule,
                        l.OtherAbsoluteNumber,
                        NullIfEmpty(l.OtherIdentifier),
                        NullIfEmpty(l.OtherSummary))).ToList()
                    : null)).ToList());
    }

    private static string? NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;

    // JSON shape. Property names are camelCased by JsonOptions; attribute names inside
    // "attributes" are kept exactly as they are in DOORS. Optional parts are omitted when null.
    private sealed record ExportDocument(
        int FormatVersion,
        DateTimeOffset ExportedAt,
        string? Database,
        string? ExportedBy,
        string? DoorsVersion,
        string? FiguresFolder,
        IReadOnlyList<ExportModule> Modules);

    private sealed record ExportModule(
        string Name,
        string FullName,
        string UniqueId,
        string? Description,
        string? Error,
        IReadOnlyList<string>? Warnings,
        IReadOnlyList<DoorsAttributeDefinition>? AttributeDefinitions,
        int? ObjectCount,
        IReadOnlyList<ExportObject>? Objects);

    private sealed record ExportObject(
        int AbsoluteNumber,
        string Identifier,
        int Level,
        int? ParentAbsoluteNumber,
        string Heading,
        string Text,
        string CreatedBy,
        string CreatedOn,
        string LastModifiedBy,
        string LastModifiedOn,
        IReadOnlyDictionary<string, string> Attributes,
        IReadOnlyList<ExportFigure>? Figures,
        IReadOnlyList<ExportLink>? Links);

    private sealed record ExportFigure(string Kind, int Index, string File);

    /// <param name="Direction"><c>out</c> (from this object) or <c>in</c> (to this object).</param>
    /// <param name="Module">The module at the other end.</param>
    /// <param name="AbsoluteNumber">The object at the other end; omitted when only its module is known.</param>
    private sealed record ExportLink(
        string Direction,
        string? LinkModule,
        string Module,
        int? AbsoluteNumber,
        string? Identifier,
        string? Text);
}
