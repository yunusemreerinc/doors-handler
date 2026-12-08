using System.Text;

namespace DoorsHandler.Core.Dxl;

/// <summary>How embedded OLE objects (pasted images, Visio/Word drawings, ...) are saved as image files.</summary>
public enum OleFigureApi
{
    /// <summary>No supported DXL function was found.</summary>
    None,

    /// <summary><c>exportPicture(EmbeddedOleObject, file, formatPNG)</c>: writes PNG files.</summary>
    ExportPicturePng,

    /// <summary><c>oleSaveBitmap(EmbeddedOleObject, file, errorMessage)</c>: writes BMP files.</summary>
    OleSaveBitmap,
}

/// <summary>Which figure-export DXL functions the connected DOORS client supports.</summary>
/// <param name="Ole">How OLE objects are saved.</param>
/// <param name="Pictures">Whether DOORS picture objects can be saved.</param>
/// <param name="Details">The DOORS compile messages for the variants that are not supported.</param>
public sealed record FigureApiSupport(OleFigureApi Ole, bool Pictures, string Details)
{
    public bool Any => Ole != OleFigureApi.None || Pictures;
}

/// <summary>
/// DXL scripts that save the figures of a module as image files.
/// </summary>
/// <remarks>
/// <para>
/// The DXL functions for saving OLE objects and pictures differ between DOORS versions and could
/// not be verified against every version. A DXL script that uses a function DOORS doesn't know
/// fails to compile as a whole, so figure export is kept apart from the module export:
/// <see cref="Probe"/> first asks DOORS (with <c>checkDXL</c>, which compiles without running)
/// which variants compile, and <see cref="ExportFigures"/> then uses only those.
/// </para>
/// <para>
/// Output lines (besides <c>OK</c>/<c>ERR</c>/<c>W</c>):
/// <c>F&lt;TAB&gt;absNo&lt;TAB&gt;index&lt;TAB&gt;kind&lt;TAB&gt;fileName</c> per saved figure, where kind is
/// <c>ole</c> or <c>picture</c> and the file is in the directory passed to the script. Failures
/// for single figures are <c>W&lt;TAB&gt;FIGURE_FAILED&lt;TAB&gt;absNo: message</c>.
/// </para>
/// </remarks>
public static class FigureScripts
{
    public const string ProbeOlePng = "OLE_PNG";
    public const string ProbeOleBitmap = "OLE_BMP";
    public const string ProbePicture = "PICTURE";

    // Declarations shared by all figure scripts (after the prelude).
    private const string Common = """
        string dhModPath = ""
        string dhDir = ""

        void dhFigure(int absNo, int index, string kind, string fileName, string err) {
            if (null err || err == "") {
                dhOut += "F"
                dhField(absNo "")
                dhField(index "")
                dhField(kind)
                dhField(fileName)
                dhOut += "\n"
            } else {
                dhOut += "W\tFIGURE_FAILED"
                dhField(absNo ": " err)
                dhOut += "\n"
            }
        }

        """;

    // Saves every OLE object in "Object Text" as <absNo>_<n>.png.
    private const string OlePng = """
        void dhOleFigures(Object o, int absNo) {
            RichText rt
            int n = 0
            for rt in o."Object Text" do {
                if (!rt.isOle) continue
                n++
                EmbeddedOleObject ole = rt.getEmbeddedOle
                string fileName = absNo "_" n ".png"
                string err = exportPicture(ole, dhDir fileName, formatPNG)
                dhFigure(absNo, n, "ole", fileName, err)
            }
        }

        """;

    // Saves every OLE object in "Object Text" as <absNo>_<n>.bmp (converted to PNG afterwards).
    private const string OleBitmap = """
        void dhOleFigures(Object o, int absNo) {
            RichText rt
            int n = 0
            for rt in o."Object Text" do {
                if (!rt.isOle) continue
                n++
                EmbeddedOleObject ole = rt.getEmbeddedOle
                string fileName = absNo "_" n ".bmp"
                string err = null
                if (!oleSaveBitmap(ole, dhDir fileName, err) && (null err || err == "")) {
                    err = "oleSaveBitmap failed"
                }
                dhFigure(absNo, n, "ole", fileName, err)
            }
        }

        """;

    private const string NoOle = """
        void dhOleFigures(Object o, int absNo) {
        }

        """;

    // Saves a DOORS picture object as <absNo>_picture.bmp (converted to PNG afterwards).
    private const string Picture = """
        void dhPictureFigures(Object o, int absNo) {
            string pictName = getPictName(o)
            if (null pictName || pictName == "") return
            string fileName = absNo "_picture.bmp"
            string err = exportPicture(o, dhDir fileName, formatBMP)
            dhFigure(absNo, 0, "picture", fileName, err)
        }

        """;

    private const string NoPicture = """
        void dhPictureFigures(Object o, int absNo) {
        }

        """;

    /// <summary>
    /// Script asking DOORS which figure variants compile. Returns <c>P&lt;TAB&gt;key&lt;TAB&gt;messages</c>
    /// per variant; empty messages mean the variant is supported.
    /// </summary>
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
        AppendProbe(sb, ProbeOlePng, DxlScripts.Prelude + Common + OlePng);
        AppendProbe(sb, ProbeOleBitmap, DxlScripts.Prelude + Common + OleBitmap);
        AppendProbe(sb, ProbePicture, DxlScripts.Prelude + Common + Picture);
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
    /// Script saving the figures of the module at <paramref name="moduleFullName"/> into
    /// <paramref name="directory"/> (which must exist), using only the supported variants.
    /// </summary>
    public static string ExportFigures(string moduleFullName, string directory, FigureApiSupport support)
    {
        var path = DxlScripts.NormalizePath(moduleFullName);
        var dir = directory.EndsWith('\\') || directory.EndsWith('/') ? directory : directory + "\\";

        var sb = new StringBuilder(DxlScripts.Prelude);
        sb.Append(Common);
        sb.Append(support.Ole switch
        {
            OleFigureApi.ExportPicturePng => OlePng,
            OleFigureApi.OleSaveBitmap => OleBitmap,
            _ => NoOle,
        });
        sb.Append(support.Pictures ? Picture : NoPicture);
        sb.Append("dhModPath = ").Append(DxlScripts.ToDxlStringLiteral(path)).Append('\n');
        sb.Append("dhDir = ").Append(DxlScripts.ToDxlStringLiteral(dir)).Append('\n');
        sb.Append("""

            bool dhWasOpen = false
            Module dhMod = null

            // Errors are suppressed so that one failing figure does not abort the others.
            noError()
            ModName_ dhRef = module(dhModPath)
            if (!null dhRef) {
                dhWasOpen = open(dhRef)
                dhMod = read(dhModPath, false)
            }
            if (!null dhMod) {
                Object o
                for o in entire dhMod do {
                    if (isDeleted(o)) continue
                    int absNo = o."Absolute Number"
                    dhOleFigures(o, absNo)
                    dhPictureFigures(o, absNo)
                }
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
}
