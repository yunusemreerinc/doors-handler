using System.Text;

namespace DoorsHandler.Core.Dxl;

/// <summary>
/// Builds the DXL scripts sent to DOORS.
/// </summary>
/// <remarks>
/// Every script returns its output through <c>oleSetResult</c> using a simple line protocol
/// that <see cref="DxlResultParser"/> understands:
/// <list type="bullet">
///   <item><c>OK</c> once the script has finished successfully,</item>
///   <item><c>ERR&lt;TAB&gt;code&lt;TAB&gt;detail</c> when it failed,</item>
///   <item><c>S&lt;TAB&gt;user&lt;TAB&gt;database&lt;TAB&gt;version</c> for session info,</item>
///   <item><c>I&lt;TAB&gt;type&lt;TAB&gt;name&lt;TAB&gt;fullName&lt;TAB&gt;uniqueId&lt;TAB&gt;description</c> per item,</item>
///   <item><c>W&lt;TAB&gt;code&lt;TAB&gt;detail</c> for non-fatal warnings.</item>
/// </list>
/// Lines may come in any order. Messages are sent as ASCII codes and translated on the .NET
/// side, so the scripts stay independent of the DOORS client's code page.
/// Field values are escaped (<c>\t</c>, <c>\n</c>, <c>\r</c>, <c>\\</c>) so they never break the protocol.
/// </remarks>
public static class DxlScripts
{
    /// <summary>
    /// Execution-cycle limit used when the user chooses to limit DXL run time: DOORS shows its
    /// "Continue / Double time / Halt" prompt after this many cycles (same value as DoorsIntegration).
    /// </summary>
    public const int DefaultCycleLimit = 1_000_000;

    /// <summary>
    /// Prefixes <paramref name="script"/> with <c>pragma runLim</c>, which sets DOORS' DXL
    /// execution-cycle limit for that script (IBM DXL Reference Manual). 0 switches the limit off,
    /// so DOORS never interrupts the script with its execution-time prompt; any other value makes
    /// DOORS ask after that many cycles. Pragmas must come first in a script.
    /// </summary>
    public static string WithRunLimit(string script, int cycles)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cycles);
        return $"pragma runLim, {cycles}\n" + script;
    }

    // Helpers shared by all scripts. Names are prefixed with "dh" to avoid clashing
    // with DXL built-ins or user-defined globals in the DOORS session.
    internal const string Prelude = """
        Buffer dhOut = create

        string dhEsc(string s) {
            if (null s) return ""
            Buffer b = create
            int n = length(s)
            int k
            for (k = 0; k < n; k++) {
                char c = s[k]
                if (c == '\\') { b += "\\\\" }
                else if (c == '\t') { b += "\\t" }
                else if (c == '\n') { b += "\\n" }
                else if (c == '\r') { b += "\\r" }
                else { b += c }
            }
            string r = stringOf(b)
            delete b
            return r
        }

        void dhField(string s) {
            dhOut += "\t"
            dhOut += dhEsc(s)
        }

        void dhFinish() {
            oleSetResult(stringOf(dhOut))
            delete dhOut
        }

        """;

    /// <summary>Script returning the current user, database name and DOORS version.</summary>
    public static string SessionInfo() => Prelude + """
        dhOut += "OK\n"
        dhOut += "S"
        dhField(doorsname())
        dhField(getDatabaseName())
        dhField(doorsInfo(infoVersion))
        dhOut += "\n"
        dhFinish()
        """;

    /// <summary>
    /// Script returning the session information (<c>S</c> line) and <paramref name="text"/> unchanged
    /// (<c>E&lt;TAB&gt;text</c>), to check the DXL round trip and how non-English characters survive it.
    /// </summary>
    public static string Ping(string text) => Prelude
        + "string dhEcho = " + ToDxlStringLiteral(text) + "\n"
        + """
        dhOut += "OK\n"
        dhOut += "S"
        dhField(doorsname())
        dhField(getDatabaseName())
        dhField(doorsInfo(infoVersion))
        dhOut += "\n"
        dhOut += "E"
        dhField(dhEcho)
        dhOut += "\n"
        dhFinish()
        """;

    /// <summary>Script listing folders, projects and modules under <paramref name="rootPath"/>.</summary>
    public static string ListItems(string rootPath, bool recursive)
    {
        var root = NormalizePath(rootPath);
        var sb = new StringBuilder(Prelude);
        sb.Append("string dhRootPath = ").Append(ToDxlStringLiteral(root)).Append('\n');
        sb.Append("bool dhRecursive = ").Append(recursive ? "true" : "false").Append('\n');
        sb.Append("""

            void dhEmit(Item i) {
                dhOut += "I"
                dhField(type(i))
                dhField(name(i))
                dhField(fullName(i))
                dhField(uniqueID(i))
                dhField(description(i))
                dhOut += "\n"
            }

            void dhScan(Folder f) {
                Item i
                for i in f do {
                    string t = type(i)
                    dhEmit(i)
                    if (dhRecursive && (t == "Folder" || t == "Project")) {
                        Folder sub = folder(fullName(i))
                        if (null sub) {
                            dhOut += "W\tFOLDER_INACCESSIBLE"
                            dhField(fullName(i))
                            dhOut += "\n"
                        } else {
                            dhScan(sub)
                        }
                    }
                }
            }

            // Errors are suppressed while scanning so that a single unreadable
            // folder does not abort the whole listing; they are reported as warnings.
            noError()
            Folder dhRoot = folder(dhRootPath)
            if (!null dhRoot) {
                dhScan(dhRoot)
            }
            string dhWarn = lastError()

            if (null dhRoot) {
                dhOut += "ERR\tROOT_NOT_FOUND"
                dhField(dhRootPath)
                dhOut += "\n"
            } else {
                dhOut += "OK\n"
                if (!null dhWarn && dhWarn != "") {
                    dhOut += "W\tDXL"
                    dhField(dhWarn)
                    dhOut += "\n"
                }
            }
            dhFinish()

            """);
        return sb.ToString();
    }

    /// <summary>
    /// Script reading every object of the formal module at <paramref name="moduleFullName"/>.
    /// </summary>
    /// <remarks>
    /// Output lines (besides <c>OK</c>/<c>ERR</c>/<c>W</c>):
    /// <list type="bullet">
    ///   <item><c>M&lt;TAB&gt;name&lt;TAB&gt;fullName&lt;TAB&gt;description</c></item>
    ///   <item><c>A&lt;TAB&gt;attributeName&lt;TAB&gt;typeName</c> for each user-defined object attribute, in order,</item>
    ///   <item><c>O&lt;TAB&gt;absNo&lt;TAB&gt;identifier&lt;TAB&gt;level&lt;TAB&gt;parentAbsNo&lt;TAB&gt;heading&lt;TAB&gt;text&lt;TAB&gt;
    ///   createdBy&lt;TAB&gt;createdOn&lt;TAB&gt;modifiedBy&lt;TAB&gt;modifiedOn</c> followed by one value per <c>A</c> line.</item>
    /// </list>
    /// The module is opened read-only and invisibly; it is closed afterwards only if it was not
    /// already open, so a module the user is working on is left alone. Soft-deleted objects are
    /// skipped; filters of the default view are ignored (<c>entire</c>).
    /// </remarks>
    /// <param name="baseline">
    /// The baseline to read instead of the current version. The baseline is loaded read-only and
    /// hidden, and closed again unless it was already open. A baseline that doesn't exist gives
    /// <c>ERR BASELINE_NOT_FOUND</c>.
    /// </param>
    public static string ReadModule(string moduleFullName, DoorsBaseline? baseline = null)
    {
        var path = NormalizePath(moduleFullName);
        var sb = new StringBuilder(Prelude);
        sb.Append("string dhModPath = ").Append(ToDxlStringLiteral(path)).Append('\n');
        sb.Append("""

            bool dhBaselineMissing = false
            Skip dhAttrNames = create
            int dhAttrCount = 0
            bool dhWasOpen = false
            Module dhMod = null

            void dhReadObjects() {
                AttrDef ad
                for ad in dhMod do {
                    if (!ad.object || ad.system) continue
                    string adName = ad.name
                    put(dhAttrNames, dhAttrCount, adName)
                    dhAttrCount++
                    dhOut += "A"
                    dhField(adName)
                    dhField(ad.typeName)
                    dhOut += "\n"
                }

                Object o
                for o in entire dhMod do {
                    if (isDeleted(o)) continue
                    int absNo = o."Absolute Number"
                    int parentNo = 0
                    Object p = parent(o)
                    if (!null p) {
                        parentNo = p."Absolute Number"
                    }
                    dhOut += "O"
                    dhField(absNo "")
                    dhField(identifier(o))
                    dhField(level(o) "")
                    dhField(parentNo "")
                    dhField(o."Object Heading" "")
                    dhField(o."Object Text" "")
                    dhField(o."Created By" "")
                    dhField(o."Created On" "")
                    dhField(o."Last Modified By" "")
                    dhField(o."Last Modified On" "")
                    int k
                    for (k = 0; k < dhAttrCount; k++) {
                        string an = ""
                        find(dhAttrNames, k, an)
                        dhField(o.an "")
                    }
                    dhOut += "\n"
                }
            }

            // Errors are suppressed so that one unreadable attribute does not abort the
            // export; they are reported as a warning instead.
            noError()

            """);
        sb.Append(baseline is null ? OpenCurrent : OpenBaseline(baseline));
        sb.Append("""
            if (!null dhMod) {
                dhOut += "M"
                dhField(name(dhMod))
                dhField(fullName(dhMod))
                dhField(description(dhMod))
                dhOut += "\n"
                dhReadObjects()
            }
            string dhWarn = lastError()

            if (dhBaselineMissing) {
                dhOut += "ERR\tBASELINE_NOT_FOUND"
                dhField(dhModPath)
                dhField(dhWarn)
                dhOut += "\n"
            } else if (null dhMod) {
                dhOut += "ERR\tMODULE_NOT_ACCESSIBLE"
                dhField(dhModPath)
                dhField(dhWarn)
                dhOut += "\n"
            } else {
                if (!dhWasOpen) {
                    close(dhMod, false)
                }
                dhOut += "OK\n"
                if (!null dhWarn && dhWarn != "") {
                    dhOut += "W\tDXL"
                    dhField(dhWarn)
                    dhOut += "\n"
                }
            }
            delete dhAttrNames
            dhFinish()

            """);
        return sb.ToString();
    }

    // Opens the current version read-only and hidden (sets dhWasOpen when it was already open).
    private const string OpenCurrent = """
        ModName_ dhRef = module(dhModPath)
        if (!null dhRef) {
            dhWasOpen = open(dhRef)
            dhMod = read(dhModPath, false)
        }

        """;

    // Opens a baseline read-only and hidden; uses it as it is when it is already loaded.
    private static string OpenBaseline(DoorsBaseline baseline)
    {
        var suffix = baseline.Suffix.Length == 0 ? "null" : ToDxlStringLiteral(baseline.Suffix);
        return $$"""
            string dhSuffix = {{suffix}}
            ModName_ dhRef = module(dhModPath)
            if (!null dhRef) {
                Baseline dhB = baseline({{baseline.Major}}, {{baseline.Minor}}, dhSuffix)
                ModuleVersion dhVer = moduleVersion(dhRef, dhB)
                if (null dhVer || !baselineExists(dhVer)) {
                    dhBaselineMissing = true
                } else {
                    dhMod = data(dhVer)
                    if (null dhMod) {
                        dhMod = load(dhVer, false)
                    } else {
                        dhWasOpen = true
                    }
                }
            }

            """;
    }

    /// <summary>Script listing the baselines of the formal module at <paramref name="moduleFullName"/>.</summary>
    /// <remarks>
    /// Opens the current version read-only and hidden (closed again unless it was already open).
    /// Output: <c>M&lt;TAB&gt;fullName</c>, then per baseline
    /// <c>B&lt;TAB&gt;major&lt;TAB&gt;minor&lt;TAB&gt;suffix&lt;TAB&gt;annotation&lt;TAB&gt;user&lt;TAB&gt;date&lt;TAB&gt;epochSeconds</c>.
    /// </remarks>
    public static string ListBaselines(string moduleFullName)
    {
        var path = NormalizePath(moduleFullName);
        var sb = new StringBuilder(Prelude);
        sb.Append("string dhModPath = ").Append(ToDxlStringLiteral(path)).Append('\n');
        sb.Append("""
            bool dhWasOpen = false
            Module dhMod = null

            string dhOrEmpty(string s) {
                if (null s) return ""
                return s
            }

            void dhReadBaselines() {
                Baseline b
                for b in dhMod do {
                    Date d = dateOf(b)
                    dhOut += "B"
                    dhField(major(b) "")
                    dhField(minor(b) "")
                    dhField(dhOrEmpty(suffix(b)))
                    dhField(dhOrEmpty(annotation(b)))
                    dhField(dhOrEmpty(user(b)))
                    if (null d) {
                        dhField("")
                        dhField("")
                    } else {
                        dhField(stringOf(d))
                        dhField(intOf(d) "")
                    }
                    dhOut += "\n"
                }
            }

            noError()

            """);
        sb.Append(OpenCurrent);
        sb.Append("""
            if (!null dhMod) {
                dhOut += "M"
                dhField(fullName(dhMod))
                dhOut += "\n"
                dhReadBaselines()
            }
            string dhWarn = lastError()

            if (null dhMod) {
                dhOut += "ERR\tMODULE_NOT_ACCESSIBLE"
                dhField(dhModPath)
                dhField(dhWarn)
                dhOut += "\n"
            } else {
                if (!dhWasOpen) {
                    close(dhMod, false)
                }
                dhOut += "OK\n"
                if (!null dhWarn && dhWarn != "") {
                    dhOut += "W\tDXL"
                    dhField(dhWarn)
                    dhOut += "\n"
                }
            }
            dhFinish()

            """);
        return sb.ToString();
    }

    /// <summary>Trims the path, ensures a leading slash and removes a trailing one (except for the root).</summary>
    public static string NormalizePath(string? path)
    {
        var p = (path ?? string.Empty).Trim().Replace('\\', '/');
        if (p.Length == 0) return "/";
        if (!p.StartsWith('/')) p = "/" + p;
        while (p.Length > 1 && p.EndsWith('/')) p = p[..^1];
        return p;
    }

    /// <summary>Encodes a .NET string as a DXL string literal.</summary>
    public static string ToDxlStringLiteral(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append(@"\n"); break;
                case '\r': sb.Append(@"\r"); break;
                case '\t': sb.Append(@"\t"); break;
                default: sb.Append(c); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
