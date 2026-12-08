namespace DoorsHandler.Core;

/// <summary>Kind of an item in the DOORS database tree, as reported by DXL <c>type(Item)</c>.</summary>
public enum DoorsItemType
{
    Unknown = 0,
    Folder,
    Project,
    Formal,
    Link,
    Descriptive,
}

/// <summary>A folder, project or module found in the DOORS database.</summary>
public sealed record DoorsItem(
    DoorsItemType Type,
    string Name,
    string FullName,
    string UniqueId,
    string Description)
{
    /// <summary>True for formal, link and descriptive modules.</summary>
    public bool IsModule => Type is DoorsItemType.Formal or DoorsItemType.Link or DoorsItemType.Descriptive;

    /// <summary>Full path of the folder/project that contains this item ("/" for top-level items).</summary>
    public string ParentPath
    {
        get
        {
            var index = FullName.LastIndexOf('/');
            return index <= 0 ? "/" : FullName[..index];
        }
    }

    public static DoorsItemType ParseType(string value) => value.Trim() switch
    {
        "Folder" => DoorsItemType.Folder,
        "Project" => DoorsItemType.Project,
        "Formal" => DoorsItemType.Formal,
        "Link" => DoorsItemType.Link,
        "Descriptive" => DoorsItemType.Descriptive,
        _ => DoorsItemType.Unknown,
    };
}

/// <summary>Information about the DOORS client session we are attached to.</summary>
public sealed record DoorsSessionInfo(string UserName, string DatabaseName, string Version);

/// <summary>Result of a module listing: the items plus any non-fatal warnings DOORS reported.</summary>
public sealed record DoorsListing(IReadOnlyList<DoorsItem> Items, IReadOnlyList<string> Warnings);

/// <summary>Raised when DOORS cannot be reached or a DXL script reports an error.</summary>
public class DoorsException : Exception
{
    public DoorsException(DoorsErrorKind kind, string message, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
        if (inner is not null) HResult = inner.HResult;
    }

    /// <summary>Why the operation failed; drives the explanation shown to the user.</summary>
    public DoorsErrorKind Kind { get; }
}

/// <summary>A user-defined object attribute of a module.</summary>
public sealed record DoorsAttributeDefinition(string Name, string Type);

/// <summary>One object (requirement, heading, ...) of a formal module.</summary>
public sealed record DoorsObject(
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
    IReadOnlyDictionary<string, string> Attributes);

/// <summary>The objects of a formal module, in document order.</summary>
public sealed record DoorsModuleContent(
    string Name,
    string FullName,
    string Description,
    IReadOnlyList<DoorsAttributeDefinition> AttributeDefinitions,
    IReadOnlyList<DoorsObject> Objects,
    IReadOnlyList<string> Warnings);

/// <summary>A figure DOORS saved as an image file.</summary>
/// <param name="AbsoluteNumber">The object the figure belongs to.</param>
/// <param name="Index">1-based position among the object's OLE objects; 0 for a picture object.</param>
/// <param name="Kind"><c>ole</c> (embedded OLE object) or <c>picture</c> (DOORS picture object).</param>
/// <param name="FileName">File name inside the directory the figures were saved to.</param>
public sealed record DoorsFigure(int AbsoluteNumber, int Index, string Kind, string FileName);

/// <summary>Figures saved for one module, plus problems with single figures.</summary>
public sealed record DoorsFigureExport(IReadOnlyList<DoorsFigure> Figures, IReadOnlyList<string> Warnings);
