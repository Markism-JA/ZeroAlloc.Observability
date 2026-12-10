namespace Observability.Generators.Models;

public enum ProbeBandKind
{
    None, // Legacy / uncontexted declaration
    Highway, // 'this in HighwayProbeContext'
    OutOfBand, // 'this in OutOfBandProbeContext'
}
