using System.Text;

namespace DoorsHandler.Core.Dxl;

/// <summary>Which DXL link functions the connected DOORS client supports.</summary>
/// <param name="Target">Code defining <c>dhTarget(Link)</c>, or null if no variant compiled (no outgoing links).</param>
/// <param name="Source">Code defining <c>dhSource(LinkRef)</c>, or null if no variant compiled (no incoming links).</param>
/// <param name="LinkModule">Code defining <c>dhLinkModule(Link)</c>; a variant returning "" when none compiled.</param>
/// <param name="SourceModules">Whether <c>for ModName_ in Object &lt;- "*"</c> compiles (to find and open source modules).</param>
/// <param name="Details">The DOORS compile messages for the variants that are not supported.</param>
public sealed record LinkApiSupport(string? Target, string? Source, string LinkModule, bool SourceModules, string Details)
{
    public bool Any => Target is not null || Source is not null;
}

/// <summary>
/// DXL scripts that read the links of a formal module's objects.
/// </summary>
/// <remarks>
/// <para>
/// Some link functions differ between DOORS versions (e.g. <c>target(Link)</c> returning a
/// <c>ModName_</c> or <c>targetVersion(Link)</c> returning a <c>ModuleVersion</c>), and a script that
/// uses an unknown function fails to compile as a whole. As for figures, <see cref="Probe"/> first
/// asks DOORS with <c>checkDXL</c> which variants compile, and <see cref="ReadLinks"/> uses only those.
/// </para>
/// <para>
/// Output lines (besides <c>OK</c>/<c>ERR</c>/<c>W</c>): <c>M&lt;TAB&gt;fullName</c>, then per link
/// <c>L&lt;TAB&gt;out|in&lt;TAB&gt;absNo&lt;TAB&gt;linkModule&lt;TAB&gt;otherModule&lt;TAB&gt;otherAbsNo&lt;TAB&gt;otherIdentifier&lt;TAB&gt;otherSummary</c>.
/// An empty otherAbsNo means only the module at the other end is known.
/// </para>
/// </remarks>
public static class LinkScripts
{
    /// <summary>Most linked modules the script opens; more are reported but not opened.</summary>
    public const int DefaultMaxLinkedModules = 64;

    private const string Globals = """
        string dhTargetName = ""
        int dhTargetAbs = 0
        string dhSourceName = ""
        int dhSourceAbs = 0

        """;

    internal static readonly (string Key, string Code)[] TargetVariants =
    [
        ("TARGET_MODNAME", """
            void dhTarget(Link dhL) {
                ModName_ dhT = target(dhL)
                dhTargetName = ""
                if (!null dhT) dhTargetName = fullName(dhT)
                dhTargetAbs = targetAbsNo(dhL)
            }

            """),
        ("TARGET_VERSION", """
            void dhTarget(Link dhL) {
                ModuleVersion dhT = targetVersion(dhL)
                dhTargetName = ""
                if (!null dhT) dhTargetName = fullName(dhT)
                dhTargetAbs = targetAbsNo(dhL)
            }

            """),
    ];

    internal static readonly (string Key, string Code)[] SourceVariants =
    [
        ("SOURCE_MODNAME", """
            void dhSource(LinkRef dhR) {
                ModName_ dhS = source(dhR)
                dhSourceName = ""
                if (!null dhS) dhSourceName = fullName(dhS)
                dhSourceAbs = sourceAbsNo(dhR)
            }

            """),
        ("SOURCE_VERSION", """
            void dhSource(LinkRef dhR) {
                ModuleVersion dhS = sourceVersion(dhR)
                dhSourceName = ""
                if (!null dhS) dhSourceName = fullName(dhS)
                dhSourceAbs = sourceAbsNo(dhR)
            }

            """),
    ];

    internal static readonly (string Key, string Code)[] LinkModuleVariants =
    [
        ("LINKMODULE_MODULE", """
            string dhLinkModule(Link dhL) {
                Module dhM = module(dhL)
                if (null dhM) return ""
                return fullName(dhM)
            }

            """),
        ("LINKMODULE_MODNAME", """
            string dhLinkModule(Link dhL) {
                ModName_ dhM = module(dhL)
                if (null dhM) return ""
                return fullName(dhM)
            }

            """),
    ];

    internal const string NoLinkModule = """
        string dhLinkModule(Link dhL) {
            return ""
        }

        """;

    internal const string SourceModulesKey = "SOURCE_MODULES";

    private const string SourceModulesCode = """
        void dhProbeSources(Object dhO) {
            ModName_ dhSrc
            for dhSrc in dhO <- "*" do {
                string dhName = fullName(dhSrc)
            }
        }

        """;

    /// <summary>Script asking DOORS which link-function variants compile, without running them.</summary>
    public static string Probe()
    {
        var sb = new StringBuilder(DxlScripts.Prelude);
        sb.Append("""
            string dhCheck(string code) {
                string e = checkDXL(code)
                if (null e) return ""
                return e
            }

            """);
        foreach (var (key, code) in TargetVariants.Concat(SourceVariants).Concat(LinkModuleVariants))
        {
            AppendProbe(sb, key, Globals + code);
        }

        AppendProbe(sb, SourceModulesKey, SourceModulesCode);
        sb.Append("""
            dhOut += "OK\n"
            dhFinish()

            """);
        return sb.ToString();
    }

    private static void AppendProbe(StringBuilder sb, string key, string code)
    {
        sb.Append("dhOut += \"P\\t").Append(key).Append("\"\n");
        sb.Append("dhField(dhCheck(").Append(DxlScripts.ToDxlStringLiteral(code)).Append("))\n");
        sb.Append("dhOut += \"\\n\"\n");
    }

    /// <summary>
    /// Script reading the links of every object of the formal module at <paramref name="moduleFullName"/>.
    /// </summary>
    /// <param name="openLinkedModules">
    /// Whether linked modules may be opened (read-only, hidden) to read the identifier and text of the
    /// objects at the other end, and to find incoming links: DOORS only knows the source object of an
    /// incoming link while its module is open. Modules the script opened are closed again.
    /// </param>
    /// <param name="maxLinkedModules">Most linked modules to open.</param>
    public static string ReadLinks(string moduleFullName, LinkApiSupport support, bool openLinkedModules,
        int maxLinkedModules = DefaultMaxLinkedModules)
    {
        var path = DxlScripts.NormalizePath(moduleFullName);
        var sb = new StringBuilder(DxlScripts.Prelude);
        sb.Append("string dhModPath = ").Append(DxlScripts.ToDxlStringLiteral(path)).Append('\n');
        sb.Append("bool dhOpenLinked = ").Append(openLinkedModules ? "true" : "false").Append('\n');
        sb.Append("int dhMaxOpen = ").Append(Math.Max(0, maxLinkedModules)).Append('\n');
        sb.Append("bool dhOutgoing = ").Append(support.Target is not null ? "true" : "false").Append('\n');
        sb.Append("bool dhIncoming = ").Append(support.Source is not null ? "true" : "false").Append('\n');
        sb.Append(Globals);
        sb.Append(support.Target ?? "void dhTarget(Link dhL) {\n}\n\n");
        sb.Append(support.Source ?? "void dhSource(LinkRef dhR) {\n}\n\n");
        sb.Append(support.LinkModule);
        sb.Append("""

            Skip dhLoaded = createString()
            Skip dhUnavailable = createString()
            Skip dhToClose = create
            int dhCloseCount = 0
            bool dhWasOpen = false
            Module dhMod = null

            // Returns the module at path p, opening it read-only and hidden if allowed.
            Module dhLoad(string p) {
                Module m = null
                if (p == "") return null
                if (find(dhLoaded, p, m)) return m
                if (find(dhUnavailable, p)) return null
                ModName_ r = module(p)
                if (null r) {
                    put(dhUnavailable, p, true)
                    return null
                }
                bool was = open(r)
                if (!was) {
                    if (!dhOpenLinked) {
                        put(dhUnavailable, p, true)
                        return null
                    }
                    if (dhCloseCount >= dhMaxOpen) {
                        put(dhUnavailable, p, true)
                        dhOut += "W\tLINKED_MODULE_LIMIT"
                        dhField(p)
                        dhOut += "\n"
                        return null
                    }
                }
                m = read(p, false)
                if (null m) {
                    put(dhUnavailable, p, true)
                    return null
                }
                put(dhLoaded, p, m)
                if (!was) {
                    put(dhToClose, dhCloseCount, m)
                    dhCloseCount++
                }
                return m
            }

            string dhSummary(Object x) {
                string s = x."Object Heading" ""
                if (s == "") s = x."Object Text" ""
                if (length(s) > 120) s = s[0:119] "..."
                if (isDeleted(x)) s = "[deleted] " s
                return s
            }

            // Writes the other end of a link: module, absolute number, identifier, summary.
            void dhOther(string p, int n, bool known) {
                string id = ""
                string sum = ""
                Module m = dhLoad(p)
                if (!null m && known && n > 0) {
                    Object x = object(n, m)
                    if (!null x) {
                        id = identifier(x)
                        sum = dhSummary(x)
                    }
                }
                dhField(p)
                if (known) dhField(n "")
                else dhField("")
                dhField(id)
                dhField(sum)
            }

            """);
        sb.Append(support.SourceModules
            ? """
                // Opens the modules incoming links come from, so DOORS reports their source objects.
                void dhOpenSources(Object o) {
                    ModName_ s
                    for s in o <- "*" do {
                        if (!null s) dhLoad(fullName(s))
                    }
                }

                // Incoming links whose source module could not be opened: only the module is known.
                void dhSourceModules(Object o, int absNo, Skip seen) {
                    ModName_ s
                    for s in o <- "*" do {
                        string sp = ""
                        if (!null s) sp = fullName(s)
                        if (sp != "" && !find(seen, sp)) {
                            put(seen, sp, true)
                            dhOut += "L\tin"
                            dhField(absNo "")
                            dhField("")
                            dhOther(sp, 0, false)
                            dhOut += "\n"
                        }
                    }
                }

                """
            : """
                void dhOpenSources(Object o) {
                }

                void dhSourceModules(Object o, int absNo, Skip seen) {
                }

                """);
        sb.Append("""

            void dhReadLinks() {
                Object o
                for o in entire dhMod do {
                    if (isDeleted(o)) continue
                    int absNo = o."Absolute Number"
                    if (dhOutgoing) {
                        Link l
                        for l in o -> "*" do {
                            dhTarget(l)
                            dhOut += "L\tout"
                            dhField(absNo "")
                            dhField(dhLinkModule(l))
                            dhOther(dhTargetName, dhTargetAbs, true)
                            dhOut += "\n"
                        }
                    }
                    if (dhIncoming) {
                        if (dhOpenLinked) dhOpenSources(o)
                        Skip seen = createString()
                        LinkRef r
                        for r in o <- "*" do {
                            dhSource(r)
                            if (!find(seen, dhSourceName)) put(seen, dhSourceName, true)
                            dhOut += "L\tin"
                            dhField(absNo "")
                            dhField("")
                            dhOther(dhSourceName, dhSourceAbs, true)
                            dhOut += "\n"
                        }
                        dhSourceModules(o, absNo, seen)
                        delete seen
                    }
                }
            }

            // Errors are suppressed so that one unreadable link or module does not abort the
            // reading; they are reported as a warning instead.
            noError()
            ModName_ dhRef = module(dhModPath)
            if (!null dhRef) {
                dhWasOpen = open(dhRef)
                dhMod = read(dhModPath, false)
            }
            if (!null dhMod) {
                put(dhLoaded, dhModPath, dhMod)
                dhOut += "M"
                dhField(fullName(dhMod))
                dhOut += "\n"
                dhReadLinks()
            }
            string dhWarn = lastError()

            // Close the linked modules this script opened, then the module itself if it was not open.
            int dhK
            Module dhC = null
            for (dhK = dhCloseCount - 1; dhK >= 0; dhK--) {
                if (find(dhToClose, dhK, dhC)) close(dhC, false)
            }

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
            delete dhLoaded
            delete dhUnavailable
            delete dhToClose
            dhFinish()

            """);
        return sb.ToString();
    }
}
