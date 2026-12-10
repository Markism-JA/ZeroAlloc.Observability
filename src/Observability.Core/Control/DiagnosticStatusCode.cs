namespace Observability.Core.Control;

/// <summary>
/// Defines wire protocol status codes returned in <see cref="DiagnosticAckWireFrame"/> responses.
/// Status codes are partitioned into signed byte ranges to enable compact transmission and fast range checks.
/// </summary>
/// <remarks>
/// <para>
/// <b>Status Code Ranges:</b>
/// <list type="bullet">
/// <item><b>Success (0..127):</b> Operation completed successfully or was queued.</item>
/// <item><b>Dispatch Errors (-1..-31):</b> Control plane routing, validation, or protocol violations.</item>
/// <item><b>Domain Errors (-32..-63):</b> Subsystem-specific preconditions, invalid parameters, or out-of-range values.</item>
/// </list>
/// </para>
/// <para>
/// All codes are represented as <see cref="sbyte"/> to optimize wire frame size and alignment.
/// </para>
/// </remarks>
public static class DiagnosticStatusCode
{
    #region Success Range (0..127)

    /// <summary>
    /// Operation completed successfully with immediate effect.
    /// </summary>
    public const sbyte Ok = 0;

    /// <summary>
    /// Command accepted, but the requested state was already active (no-operation).
    /// </summary>
    public const sbyte OkNoOp = 1;

    /// <summary>
    /// Command accepted and queued for asynchronous execution.
    /// </summary>
    public const sbyte OkQueued = 2;
    #endregion

    #region Control Plane Dispatch Errors (-1..-31)

    /// <summary>
    /// An unspecified or unhandled error occurred during command processing.
    /// </summary>
    public const sbyte UnknownError = -1;

    /// <summary>
    /// Wire frame magic number validation failed. Frame may be corrupted or protocol mismatch.
    /// </summary>
    public const sbyte InvalidMagic = -2;

    /// <summary>
    /// Protocol ABI version incompatibility between sender and receiver.
    /// </summary>
    public const sbyte AbiVersionMismatch = -3;

    /// <summary>
    /// Frame routed to wrong node ID.
    /// </summary>
    /// <summary>
    /// Frame routed to wrong node ID.
    /// </summary>
    public const sbyte TargetNodeMismatch = -4;

    /// <summary>
    /// Target subsystem slot inactive or unregistered.
    /// </summary>
    /// <summary>
    /// Target subsystem slot inactive or unregistered.
    /// </summary>
    public const sbyte SubsystemNotFound = -5;

    /// <summary>
    /// Subsystem does not recognize or handle the specified opcode.
    /// </summary>
    public const sbyte UnknownOpcode = -6;

    /// <summary>
    /// Wire frame payload failed validation due to incorrect length, alignment, or malformed content.
    /// </summary>
    public const sbyte MalformedPayload = -7;

    #endregion

    #region Subsystem Domain & Gate Errors (-32..-63)

    /// <summary>
    /// Subsystem not in a valid state to execute.
    /// </summary>
    public const sbyte PreconditionFailed = -32;

    /// <summary>
    /// HighwayId is greater than the configured count.
    /// </summary>
    public const sbyte HighwayOutOfRange = -33;

    /// <summary>
    /// Severity level is out of bounds of <see cref="DiagnosticLevel"/>
    /// </summary>
    public const sbyte InvalidLevel = -34;

    #endregion
}
