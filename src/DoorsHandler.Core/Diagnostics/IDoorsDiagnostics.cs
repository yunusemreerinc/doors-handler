using DoorsHandler.Core.Dxl;

namespace DoorsHandler.Core.Diagnostics;

/// <summary>The answer to a DXL round trip.</summary>
/// <param name="Echo">The test text as DOORS returned it.</param>
/// <param name="Elapsed">Time from sending the script to receiving the answer.</param>
public sealed record DoorsPing(DoorsSessionInfo Session, string Echo, TimeSpan Elapsed);

/// <summary>Which optional DXL functions the connected DOORS client supports.</summary>
public sealed record DxlSupport(FigureApiSupport Figures, LinkApiSupport Links);

/// <summary>Extra operations a client offers for the diagnostics; optional, so test doubles needn't implement them.</summary>
public interface IDoorsDiagnostics
{
    /// <summary>The DXL execution-cycle limit sent with every script (0 = no limit).</summary>
    int ExecutionCycleLimit { get; }

    /// <summary>Runs a minimal DXL script that returns the session information and echoes <paramref name="text"/>.</summary>
    Task<DoorsPing> PingAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Asks DOORS which figure and link functions compile, without running them.</summary>
    Task<DxlSupport> CheckDxlSupportAsync(CancellationToken cancellationToken = default);
}
