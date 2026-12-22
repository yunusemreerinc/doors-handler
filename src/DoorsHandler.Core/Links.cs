namespace DoorsHandler.Core;

public enum DoorsLinkDirection
{
    /// <summary>From an object of the module that was read to another object.</summary>
    Outgoing,

    /// <summary>From another object to an object of the module that was read.</summary>
    Incoming,
}

/// <summary>One link of an object in the module that was read.</summary>
/// <param name="AbsoluteNumber">The object in the module that was read.</param>
/// <param name="LinkModule">Full name of the link module (the link type); empty when DOORS didn't say.</param>
/// <param name="OtherModule">Full name of the module at the other end.</param>
/// <param name="OtherAbsoluteNumber">
/// The object at the other end; null when only its module is known (an incoming link whose source
/// module could not be opened).
/// </param>
/// <param name="OtherIdentifier">Identifier of the other object; empty when its module could not be opened.</param>
/// <param name="OtherSummary">Heading or the start of the text of the other object; empty when unknown.</param>
public sealed record DoorsLink(
    DoorsLinkDirection Direction,
    int AbsoluteNumber,
    string LinkModule,
    string OtherModule,
    int? OtherAbsoluteNumber,
    string OtherIdentifier,
    string OtherSummary)
{
    /// <summary>The other end for display, e.g. "SRS-12 The system shall …" or the module's name.</summary>
    public string OtherText
    {
        get
        {
            var name = OtherModule[(OtherModule.LastIndexOf('/') + 1)..];
            if (OtherIdentifier.Length > 0) return OtherSummary.Length > 0 ? $"{OtherIdentifier} {OtherSummary}" : OtherIdentifier;
            return OtherAbsoluteNumber is { } n ? $"{name} #{n}" : $"{name} (object unknown)";
        }
    }
}

/// <summary>The links of one formal module's objects, plus problems that didn't stop the reading.</summary>
public sealed record DoorsModuleLinks(string ModuleFullName, IReadOnlyList<DoorsLink> Links, IReadOnlyList<string> Warnings);
