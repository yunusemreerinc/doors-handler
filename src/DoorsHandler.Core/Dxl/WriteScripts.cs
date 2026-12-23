using System.Globalization;
using System.Text;
using DoorsHandler.Core.Writing;

namespace DoorsHandler.Core.Dxl;

/// <summary>
/// Builds the only scripts that change DOORS data.
/// </summary>
/// <remarks>
/// How they protect the data:
/// <list type="bullet">
///   <item>All text travels as ASCII (<see cref="Encode"/>), so no character is lost to the client's code page.</item>
///   <item>A module that is already open in DOORS is never touched: it may hold the user's unsaved work.</item>
///   <item>Every change is checked before the first one is made, including that the old value is still the expected one.</item>
///   <item>Each value is read back after it is set. On any problem the module is closed without saving, which discards all changes.</item>
/// </list>
/// Output lines (besides <c>OK</c>/<c>ERR</c>):
/// <c>K&lt;TAB&gt;OPEN|LOCKED</c>; per change <c>C&lt;TAB&gt;index&lt;TAB&gt;code&lt;TAB&gt;kind</c>;
/// <c>R&lt;TAB&gt;index&lt;TAB&gt;storedValue</c>; and <c>T&lt;TAB&gt;SAVED|REFUSED|NOT_SAVED&lt;TAB&gt;message</c>.
/// </remarks>
public static class WriteScripts
{
    /// <summary>
    /// Raise this whenever <see cref="ApplyChanges"/> or <see cref="CheckChanges"/> changes: a passed
    /// write test only counts for the scripts it was run with.
    /// </summary>
    public const int Revision = 1;

    /// <summary>Most changes sent to DOORS in one script; more are written in several steps.</summary>
    public const int MaxChanges = 500;

    /// <summary>Most characters of old and new values sent to DOORS in one script.</summary>
    public const int MaxCharacters = 500_000;

    internal const string CheckKey = "WRITE_CHECK";
    internal const string CreateKey = "WRITE_CREATE";

    /// <summary>Ways to open a module for exclusive editing, best first: hidden, standard view, no lock dialog.</summary>
    internal static readonly (string Key, string Code)[] EditVariants =
    [
        ("WRITE_EDIT4", "edit(dhModPath, false, true, true)"),
        ("WRITE_EDIT3", "edit(dhModPath, false, true)"),
        ("WRITE_EDIT2", "edit(dhModPath, false)"),
    ];

    private const string Decoder = """
        // Text arrives as ASCII: a tilde and four lowercase hex digits stand for one character.
        string dhDec(string s) {
            Buffer b = create
            int n = length(s)
            int k = 0
            while (k < n) {
                char c = s[k]
                if (c == '~') {
                    int v = 0
                    int j
                    for (j = 1; j <= 4; j++) {
                        int d = intOf(s[k + j])
                        if (d <= 57) { d = d - 48 } else { d = d - 87 }
                        v = v * 16 + d
                    }
                    b += charOf(v)
                    k = k + 5
                } else {
                    b += c
                    k = k + 1
                }
            }
            string r = stringOf(b)
            delete b
            return r
        }

        """;

    private const string Common = """
        Module dhMod = null
        Skip dhObjects = create
        Skip dhAbsNos = create
        Skip dhNames = create
        Skip dhOlds = create
        Skip dhNews = create
        Skip dhLosses = create
        int dhCount = 0
        string dhKind = "other"

        void dhChange(int absNo, string attrName, string oldValue, string newValue, int loss) {
            put(dhAbsNos, dhCount, absNo)
            put(dhNames, dhCount, dhDec(attrName))
            put(dhOlds, dhCount, dhDec(oldValue))
            put(dhNews, dhCount, dhDec(newValue))
            put(dhLosses, dhCount, loss)
            dhCount++
        }

        void dhFindObjects() {
            Object o
            for o in entire dhMod do {
                if (isDeleted(o)) continue
                int absNo = o."Absolute Number"
                put(dhObjects, absNo, o)
            }
        }

        bool dhHasLine(string lines, string v) {
            int off = 0
            int len = 0
            return findPlainText("\n" lines "\n", "\n" v "\n", off, len, true)
        }

        int dhLineCount(string s) {
            if (length(s) == 0) return 0
            int n = 1
            int k
            for (k = 0; k < length(s); k++) {
                if (s[k] == '\n') n++
            }
            return n
        }

        // Every line has to be one of the values of the enumeration, and only once.
        bool dhEnumValid(AttrDef ad, string v) {
            AttrType at = ad.type
            int lines = dhLineCount(v)
            if (lines > 1 && !ad.multi) return false
            int found = 0
            int k
            for (k = 0; k < at.size; k++) {
                if (dhHasLine(v, at.strings[k])) found++
            }
            return found == lines
        }

        bool dhEnumSame(AttrDef ad, string a, string b) {
            AttrType at = ad.type
            int k
            for (k = 0; k < at.size; k++) {
                if (dhHasLine(a, at.strings[k]) != dhHasLine(b, at.strings[k])) return false
            }
            return true
        }

        // 0: plain text, 1: formatted, 2: contains an embedded picture or document.
        int dhStyle(Object o, string an) {
            int style = 0
            string rich = richTextWithOle(o.an)
            RichTextParagraph rp
            RichText rt
            for rp in rich do {
                if (rp.isBullet || rp.indentLevel > 0) style = 1
                for rt in rp do {
                    if (rt.isOle) return 2
                    if (rt.bold || rt.italic || rt.underline || rt.strikethru || rt.superscript || rt.subscript) style = 1
                }
            }
            // Characters in the Symbol font read differently as Unicode, and would lose that font.
            string plain = o.an ""
            if (unicodeString(o.an) != plain) style = 1
            return style
        }

        string dhCheckChange(int i, bool commit) {
            int absNo = 0
            string an = ""
            string oldValue = ""
            string newValue = ""
            int loss = 0
            Object o = null
            dhKind = "other"
            find(dhAbsNos, i, absNo)
            find(dhNames, i, an)
            find(dhOlds, i, oldValue)
            find(dhNews, i, newValue)
            find(dhLosses, i, loss)
            if (!find(dhObjects, absNo, o)) return "OBJECT_MISSING"
            AttrDef ad = find(dhMod, an)
            if (null ad) return "ATTR_MISSING"
            if (!ad.object || ad.dxl) return "ATTR_READONLY"
            if (ad.system && an != "Object Heading" && an != "Object Text") return "ATTR_READONLY"
            AttrType at = ad.type
            if (null at) return "ATTR_READONLY"
            if (at.type == attrText || at.type == attrString) {
                dhKind = "text"
            } else if (at.type == attrEnumeration) {
                dhKind = "enum"
            }
            if (!canRead(o.an)) return "NOT_WRITABLE"
            string cur = o.an ""
            if (cur != oldValue) return "CHANGED"
            if (dhKind == "enum" && !dhEnumValid(ad, newValue)) return "INVALID"
            if (dhKind == "other" && newValue != "" && !attributeValue(ad, newValue)) return "INVALID"
            if (dhKind == "text") {
                int style = dhStyle(o, an)
                if (style == 2) return "OLE"
                if (style == 1 && loss == 0) return "FORMATTED"
            }
            if (commit) {
                if (!canModify(o)) return "NOT_WRITABLE"
                if (!canWrite(o.an)) return "NOT_WRITABLE"
            }
            return "READY"
        }

        bool dhCheckAll(bool commit) {
            bool ready = true
            int i
            for (i = 0; i < dhCount; i++) {
                string code = dhCheckChange(i, commit)
                string e = lastError()
                noError()
                if (!null e && e != "") code = "ERROR"
                if (code != "READY") ready = false
                dhOut += "C"
                dhField(i "")
                dhField(code)
                dhField(dhKind)
                dhOut += "\n"
            }
            return ready
        }

        void dhCleanUp() {
            delete dhObjects
            delete dhAbsNos
            delete dhNames
            delete dhOlds
            delete dhNews
            delete dhLosses
        }

        """;

    /// <summary>
    /// Script checking the changes with the module opened read-only and hidden (closed again unless it
    /// was already open). Rights are only checked when writing, because DOORS reports every value of a
    /// read-only module as not writable.
    /// </summary>
    public static string CheckChanges(string moduleFullName, IReadOnlyList<ValueChange> changes) =>
        Begin(moduleFullName, changes) + """
            noError()
            bool dhWasOpen = false
            ModName_ dhRef = module(dhModPath)
            if (!null dhRef) {
                dhWasOpen = open(dhRef)
                if (dhWasOpen) {
                    dhOut += "K\tOPEN\n"
                } else if (isLocked(dhRef)) {
                    dhOut += "K\tLOCKED\n"
                }
                dhMod = read(dhModPath, false)
            }
            string dhOpenError = lastError()
            noError()
            if (null dhMod) {
                dhOut += "ERR\tMODULE_NOT_ACCESSIBLE"
                dhField(dhModPath)
                dhField(dhOpenError)
                dhOut += "\n"
            } else {
                dhFindObjects()
                bool dhReady = dhCheckAll(false)
                if (!dhWasOpen) {
                    close(dhMod, false)
                }
                dhOut += "OK\n"
            }
            string dhLast = lastError()
            dhCleanUp()
            dhFinish()

            """;

    /// <summary>
    /// Script making the changes: all of them, or none. See the remarks of <see cref="WriteScripts"/>.
    /// </summary>
    /// <param name="editCode">The supported expression from <see cref="WriteApiSupport.EditCode"/>.</param>
    public static string ApplyChanges(string moduleFullName, IReadOnlyList<ValueChange> changes, string editCode) =>
        Begin(moduleFullName, changes) + """
            string dhApplyAll() {
                int i
                for (i = 0; i < dhCount; i++) {
                    int absNo = 0
                    string an = ""
                    string newValue = ""
                    Object o = null
                    find(dhAbsNos, i, absNo)
                    find(dhNames, i, an)
                    find(dhNews, i, newValue)
                    find(dhObjects, absNo, o)
                    AttrDef ad = find(dhMod, an)
                    AttrType at = ad.type
                    string where = "object " absNo ", attribute " an ": "
                    o.an = newValue
                    string e = lastError()
                    noError()
                    if (!null e && e != "") return where e
                    string stored = o.an ""
                    if (at.type == attrText || at.type == attrString) {
                        if (stored != newValue) return where "DOORS did not store the text unchanged"
                    } else if (at.type == attrEnumeration) {
                        if (!dhEnumSame(ad, stored, newValue)) return where "DOORS did not store the selected values"
                    } else if ((stored == "") != (newValue == "")) {
                        return where "DOORS did not store the value"
                    }
                    dhOut += "R"
                    dhField(i "")
                    dhField(stored)
                    dhOut += "\n"
                }
                return ""
            }

            void dhOutcome(string outcome, string message) {
                dhOut += "T"
                dhField(outcome)
                dhField(message)
                dhOut += "\nOK\n"
            }

            void dhError(string code, string message) {
                dhOut += "ERR"
                dhField(code)
                dhField(dhModPath)
                dhField(message)
                dhOut += "\n"
            }

            noError()
            Module dhPrevious = current Module
            bool dhWasOpen = false
            ModName_ dhRef = module(dhModPath)
            if (!null dhRef) {
                dhWasOpen = open(dhRef)
            }
            if (!null dhRef && !dhWasOpen) {

            """
            + "    dhMod = " + editCode + "\n"
            + """
            }
            string dhOpenError = lastError()
            noError()
            if (null dhRef) {
                dhError("MODULE_NOT_ACCESSIBLE", dhOpenError)
            } else if (dhWasOpen) {
                dhError("MODULE_OPEN", "")
            } else if (null dhMod) {
                dhError("MODULE_LOCKED", dhOpenError)
            } else if (!isEdit(dhMod)) {
                close(dhMod, false)
                dhError("MODULE_LOCKED", dhOpenError)
            } else {
                dhFindObjects()
                if (!dhCheckAll(true)) {
                    close(dhMod, false)
                    dhOutcome("REFUSED", "")
                } else {
                    string dhFailure = dhApplyAll()
                    if (dhFailure == "") {
                        save(dhMod)
                        string dhSaveError = lastError()
                        noError()
                        if (!null dhSaveError && dhSaveError != "") {
                            dhFailure = "saving the module: " dhSaveError
                        } else if (unsaved(dhMod)) {
                            dhFailure = "saving the module: it still has unsaved changes"
                        }
                    }
                    // Closing without saving discards the changes that were not saved.
                    bool dhClosed = close(dhMod, false)
                    if (dhFailure == "") {
                        dhOutcome("SAVED", "")
                    } else if (!dhClosed) {
                        dhOutcome("NOT_SAVED", dhFailure ". The module could not be closed and may still be open with unsaved changes: close DOORS without saving")
                    } else {
                        dhOutcome("NOT_SAVED", dhFailure)
                    }
                }
            }
            string dhLast = lastError()
            noError()
            if (!null dhPrevious) {
                current = dhPrevious
            }
            dhLast = lastError()
            dhCleanUp()
            dhFinish()

            """;

    /// <summary>Script creating the module for the write test; see <see cref="WriteTestModule"/>.</summary>
    public static string CreateTestModule(string folder, string name)
    {
        var parent = DxlScripts.NormalizePath(folder);
        var path = parent == "/" ? "/" + name : $"{parent}/{name}";
        var sb = new StringBuilder(DxlScripts.Prelude).Append(Decoder);
        sb.Append("string dhFolderPath = dhDec(").Append(Encode(parent)).Append(")\n");
        sb.Append("string dhModPath = dhDec(").Append(Encode(path)).Append(")\n");
        sb.Append($$"""
            Module dhMod = null

            void dhFill() {
                create object type "Text" attribute "{{WriteTestModule.TextAttribute}}"
                create object type "Integer" attribute "{{WriteTestModule.NumberAttribute}}"
                create object type "Boolean" attribute "{{WriteTestModule.ChoiceAttribute}}"
                Object o = create(dhMod)
                o."Object Heading" = "{{WriteTestModule.Heading}}"
                o = create(after(o))
                o."Object Text" = "{{WriteTestModule.PlainText}}"
                o."{{WriteTestModule.TextAttribute}}" = "{{WriteTestModule.PlainText}}"
                o."{{WriteTestModule.NumberAttribute}}" = "{{WriteTestModule.Number}}"
                o."{{WriteTestModule.ChoiceAttribute}}" = "{{WriteTestModule.Choice}}"
                o = create(after(o))
                o."Object Text" = richText("{\\b Bold} text")
            }

            noError()
            Module dhPrevious = current Module
            string dhFail = ""
            Folder dhParent = folder(dhFolderPath)
            Item dhExisting = item(dhModPath)
            if (null dhParent) {
                dhFail = "ROOT_NOT_FOUND"
            } else if (!canCreate(dhParent)) {
                dhFail = "CANNOT_CREATE"
            } else if (!null dhExisting) {
                dhFail = "NAME_TAKEN"
            } else {
                dhMod = create(dhModPath, "{{WriteTestModule.Description}}", "DHT", 1, false)
                if (null dhMod) {
                    dhFail = "CREATE_FAILED"
                } else {
                    current = dhMod
                    dhFill()
                    save(dhMod)
                }
            }
            string dhMessage = lastError()
            noError()
            if (!null dhMod) {
                if (!null dhMessage && dhMessage != "") dhFail = "CREATE_FAILED"
                close(dhMod, false)
            }
            if (dhFail != "") {
                dhOut += "ERR"
                dhField(dhFail)
                if (dhFail == "ROOT_NOT_FOUND" || dhFail == "CANNOT_CREATE") {
                    dhField(dhFolderPath)
                } else {
                    dhField(dhModPath)
                }
                dhField(dhMessage)
                dhOut += "\n"
            } else {
                dhOut += "OK\nM"
                dhField(dhModPath)
                dhOut += "\n"
            }
            if (!null dhPrevious) {
                current = dhPrevious
            }
            string dhLast = lastError()
            dhFinish()

            """);
        return sb.ToString();
    }

    /// <summary>
    /// Script asking DOORS to compile, but not run, the write scripts exactly as they are used.
    /// Returns <c>P&lt;TAB&gt;key&lt;TAB&gt;messages</c> per script.
    /// </summary>
    public static string Probe()
    {
        ValueChange[] sample = [new(1, "Object Text", "a", "b")];
        var sb = new StringBuilder(DxlScripts.Prelude);
        sb.Append("""
            string dhCheck(string code) {
                string e = checkDXL(code)
                if (null e) return ""
                return e
            }

            """);
        AppendProbe(sb, CheckKey, CheckChanges("/", sample));
        AppendProbe(sb, CreateKey, CreateTestModule("/", "x"));
        foreach (var (key, code) in EditVariants) AppendProbe(sb, key, ApplyChanges("/", sample, code));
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

    private static string Begin(string moduleFullName, IReadOnlyList<ValueChange> changes)
    {
        if (changes.Count > MaxChanges) throw new ArgumentException($"At most {MaxChanges} changes fit into one script.", nameof(changes));

        var sb = new StringBuilder(DxlScripts.Prelude).Append(Decoder).Append(Common);
        sb.Append("string dhModPath = dhDec(").Append(Encode(DxlScripts.NormalizePath(moduleFullName))).Append(")\n");
        foreach (var c in changes)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"dhChange({c.AbsoluteNumber}, {Encode(c.Attribute)}, {Encode(c.ExpectedValue)}, {Encode(c.NewValue)}, {(c.AllowFormattingLoss ? 1 : 0)})\n");
        }

        return sb.ToString();
    }

    /// <summary>
    /// A DXL string literal for <c>dhDec</c>: printable ASCII stays as it is, everything else (and the
    /// tilde itself) becomes <c>~</c> and four hex digits.
    /// </summary>
    internal static string Encode(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c is >= ' ' and < '\x7f' and not '~') sb.Append(c);
            else sb.Append('~').Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
        }

        return DxlScripts.ToDxlStringLiteral(sb.ToString());
    }
}
