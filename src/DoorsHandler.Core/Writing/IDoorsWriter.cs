namespace DoorsHandler.Core.Writing;

/// <summary>
/// Changing values in DOORS. Kept apart from <see cref="IDoorsClient"/>, which only ever reads, so
/// it is always visible where the app can change data. Use it through <see cref="ModuleUpdater"/>,
/// which refuses to write until the write test has passed on the connected DOORS.
/// </summary>
public interface IDoorsWriter
{
    /// <summary>Asks DOORS whether the write scripts compile in this version; changes nothing.</summary>
    Task<WriteApiSupport> CheckWriteSupportAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a small formal module for the write test: a heading, a plain object and an object with
    /// formatted text, with the attributes in <see cref="WriteTestModule"/>. Fails if the name is taken.
    /// </summary>
    /// <returns>The full path of the new module.</returns>
    Task<string> CreateTestModuleAsync(string folder, string name, CancellationToken cancellationToken = default);

    /// <summary>Checks, read-only, whether the changes could be made; changes nothing.</summary>
    Task<ModuleChangeCheck> CheckChangesAsync(
        string moduleFullName, IReadOnlyList<ValueChange> changes, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes all changes and saves the module, or changes nothing: the module is opened for exclusive
    /// editing, every change is checked again (including that the value is still
    /// <see cref="ValueChange.ExpectedValue"/>), and on any problem the module is closed without saving.
    /// Can't be cancelled once started. Throws <see cref="DoorsErrorKind.WriteUnconfirmed"/> when DOORS
    /// didn't report how it ended.
    /// </summary>
    Task<ModuleWriteResult> ApplyChangesAsync(string moduleFullName, IReadOnlyList<ValueChange> changes);
}

/// <summary>One attribute value to change.</summary>
/// <param name="ExpectedValue">The value DOORS must still have, exactly as it was read; otherwise nothing is written.</param>
/// <param name="AllowFormattingLoss">Whether text with bold, bullets, symbols, … may be replaced by plain text.</param>
public sealed record ValueChange(
    int AbsoluteNumber, string Attribute, string ExpectedValue, string NewValue, bool AllowFormattingLoss = false);

/// <summary>Whether, and why not, a change can be made.</summary>
public enum ChangeCheckCode
{
    Ready,
    ObjectMissing,
    ValueChanged,
    AttributeMissing,
    AttributeReadOnly,
    NotWritable,
    InvalidValue,

    /// <summary>The text holds an embedded picture or document, which plain text would delete.</summary>
    ContainsOle,

    /// <summary>The text is formatted and <see cref="ValueChange.AllowFormattingLoss"/> is not set.</summary>
    Formatted,
    Unknown,
}

public enum AttributeKind
{
    Text,
    Enumeration,
    Other,
}

public sealed record ChangeCheck(ChangeCheckCode Code, AttributeKind Kind)
{
    public string Explanation => Code switch
    {
        ChangeCheckCode.Ready => "Can be written.",
        ChangeCheckCode.ObjectMissing => "The object no longer exists in DOORS, or you can't read it.",
        ChangeCheckCode.ValueChanged => "The value was changed in DOORS in the meantime.",
        ChangeCheckCode.AttributeMissing => "The module has no such attribute.",
        ChangeCheckCode.AttributeReadOnly => "DOORS calculates or maintains this attribute itself, so it can't be changed.",
        ChangeCheckCode.NotWritable => "You don't have the right to change this value, or it is locked.",
        ChangeCheckCode.InvalidValue => "DOORS doesn't accept this value for the attribute (wrong type, or not in its list of values).",
        ChangeCheckCode.ContainsOle => "The text contains an embedded picture or document, which would be deleted. Change it in DOORS.",
        ChangeCheckCode.Formatted => "The text has formatting (bold, bullets, symbols, …), which would be lost.",
        _ => "DOORS could not check this change.",
    };
}

/// <summary>The result of checking a module's changes; <see cref="Checks"/> is in the order of the changes.</summary>
public sealed record ModuleChangeCheck(string FullName, bool IsOpen, bool IsLocked, IReadOnlyList<ChangeCheck> Checks);

public enum WriteOutcome
{
    /// <summary>All changes were made and saved.</summary>
    Saved,

    /// <summary>At least one change couldn't be made, so nothing was changed.</summary>
    Refused,

    /// <summary>DOORS reported a problem while changing or saving; the module was closed without saving.</summary>
    NotSaved,
}

/// <param name="Checks">The checks made right before writing, in the order of the changes.</param>
/// <param name="StoredValues">What DOORS stored for each change (e.g. a date in its own format); empty unless saved.</param>
/// <param name="Message">What DOORS reported, for <see cref="WriteOutcome.NotSaved"/>.</param>
public sealed record ModuleWriteResult(
    WriteOutcome Outcome, IReadOnlyList<ChangeCheck> Checks, IReadOnlyList<string> StoredValues, string Message);

/// <summary>Which write scripts compile in the connected DOORS.</summary>
/// <param name="EditCode">The DXL expression that opens a module for exclusive editing; null if there is none.</param>
/// <param name="Details">Compiler messages for the scripts that didn't compile.</param>
public sealed record WriteApiSupport(string? EditCode, bool Check, bool CreateTestModule, string Details)
{
    public bool CanWrite => EditCode is not null && Check;
}

/// <summary>What the write test's module contains.</summary>
public static class WriteTestModule
{
    public const string TextAttribute = "DH Test Text";
    public const string NumberAttribute = "DH Test Number";
    public const string ChoiceAttribute = "DH Test Choice";

    public const string Heading = "DOORS Handler write test";
    public const string PlainText = "Original text";
    public const string FormattedText = "Bold text";
    public const string Number = "1";
    public const string Choice = "False";

    public const string Description = "Created by the DOORS Handler write test. Can be deleted.";
}
