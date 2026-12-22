namespace DoorsHandler.Core;

/// <summary>High-level access to a DOORS database.</summary>
public interface IDoorsClient : IDisposable
{
    bool IsConnected { get; }

    /// <summary>Attaches to DOORS and returns information about the logged-in session.</summary>
    Task<DoorsSessionInfo> ConnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists folders, projects and modules under <paramref name="rootPath"/>
    /// ("/" is the database root).
    /// </summary>
    Task<DoorsListing> ListItemsAsync(string rootPath, bool recursive, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads all objects of the formal module at <paramref name="moduleFullName"/>.
    /// The module is opened read-only and closed again unless the user already had it open.
    /// </summary>
    Task<DoorsModuleContent> ReadModuleAsync(string moduleFullName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the figures (embedded OLE objects and picture objects) of the formal module at
    /// <paramref name="moduleFullName"/> as image files in <paramref name="directory"/>, which must exist.
    /// Throws a <see cref="DoorsException"/> with <see cref="DoorsErrorKind.FiguresNotSupported"/> when
    /// the DOORS client has none of the DXL functions needed.
    /// </summary>
    Task<DoorsFigureExport> ExportFiguresAsync(string moduleFullName, string directory, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the outgoing and incoming links of every object of the formal module at
    /// <paramref name="moduleFullName"/>. With <paramref name="openLinkedModules"/>, linked modules are
    /// opened read-only to read the objects at the other end (and closed again); otherwise those objects
    /// are only known by module and number, and incoming links only by their source module unless that
    /// module is already open. Throws a <see cref="DoorsException"/> with
    /// <see cref="DoorsErrorKind.LinksNotSupported"/> when the DOORS client has none of the DXL functions needed.
    /// </summary>
    Task<DoorsModuleLinks> ReadLinksAsync(string moduleFullName, bool openLinkedModules, CancellationToken cancellationToken = default);

    /// <summary>Lists the baselines of the formal module at <paramref name="moduleFullName"/>, oldest first.</summary>
    Task<DoorsBaselineList> ListBaselinesAsync(string moduleFullName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads all objects of a baseline of the formal module at <paramref name="moduleFullName"/>,
    /// like <see cref="ReadModuleAsync"/> does for the current version. The baseline is opened
    /// read-only and closed again unless it was already open.
    /// </summary>
    Task<DoorsModuleContent> ReadBaselineAsync(string moduleFullName, DoorsBaseline baseline, CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional capability of an <see cref="IDxlExecutor"/> that talks to a DOORS client on this computer.
/// It lets <see cref="DxlDoorsClient.ConnectAsync"/> wait for a DOORS that Windows has started but that
/// doesn't accept connections yet (typically until the user has logged in) without starting another one.
/// </summary>
public interface IDoorsStartupControl
{
    /// <summary>
    /// When false, the executor may only connect to a DOORS that is already running and registered as
    /// such; it never starts DOORS. True by default.
    /// </summary>
    bool AllowStartingDoors { get; set; }

    /// <summary>Number of DOORS client processes running in this Windows session.</summary>
    int CountRunningClients();

    /// <summary>
    /// True when a running DOORS client shows a main application window, as it does once the user has
    /// logged in, and not only a login or splash dialog.
    /// </summary>
    bool ClientShowsMainWindow();
}

/// <summary>Runs a DXL script inside DOORS and returns the string the script passed to <c>oleSetResult</c>.</summary>
public interface IDxlExecutor : IDisposable
{
    Task<string> ExecuteAsync(string dxl, CancellationToken cancellationToken = default);
}
