using M069.Scratchpad.Sp2;

namespace M069.Scratchpad.Sp3;

using Detour = M069.Scratchpad.Sp2.Detour;
using Steering = M069.Scratchpad.Sp2.Steering;

/// <summary>SP3 candidates. The values were settled on development fixtures and seeds 47 to 49 only.</summary>
internal static class Policies
{
    public static readonly Policy P = new("P", Steering.Predictive) { Horizon = 0.6 };
    public static readonly Policy PShort = P with { Name = "P-h0.3", Horizon = 0.3 };
    public static readonly Policy PLong = P with { Name = "P-h1.2", Horizon = 1.2 };
    public static readonly Policy PSnapshot = P with { Name = "P-snapshot", Snapshot = true };
    public static readonly Policy D = new("D", Steering.Reciprocal) { Horizon = 1.0, Bias = 1, Margin = 2 };

    /// <summary>Without the two adaptations to this engine.</summary>
    public static readonly Policy DExact = D with { Name = "D-exact", Bias = 0, Margin = 0 };
    public static readonly Policy DNoMargin = D with { Name = "D-nomargin", Margin = 0 };
    public static readonly Policy DNoBias = D with { Name = "D-nobias", Bias = 0 };
    public static readonly Policy DShort = D with { Name = "D-h0.5", Horizon = 0.5 };
    public static readonly Policy DLong = D with { Name = "D-h2", Horizon = 2 };
    public static readonly Policy DStationary = D with { Name = "D-resp", Responsibility = 1 };
    public static readonly Policy DFull = D with { Name = "D-alpha1", Responsibility = 2 };
    public static readonly Policy W = new("W", Steering.Boundary);
    public static readonly Policy F = new("F", Steering.Leader);
    public static readonly Policy FAlign = F with { Name = "F-align", AlignOnly = true };
    public static readonly Policy CI100 = Policy.C with { Name = "C+I100", Hold = 0.1 };
    public static readonly Policy CI = Policy.C with { Name = "C+I300", Hold = 0.3 };
    public static readonly Policy CI600 = Policy.C with { Name = "C+I600", Hold = 0.6 };
    public static readonly Policy PI100 = P with { Name = "P+I100", Hold = 0.1 };
    public static readonly Policy PI = P with { Name = "P+I300", Hold = 0.3 };
    public static readonly Policy PI600 = P with { Name = "P+I600", Hold = 0.6 };
    public static readonly Policy Search = new("L2+", Steering.Direct) { Detour = Detour.Search };
    public static readonly Policy HP = P with { Name = "H-P+L2+", Detour = Detour.Search, Delay = 0.5, FallBack = true };
    public static readonly Policy HW = W with { Name = "H-W+L2+", Detour = Detour.Search, Delay = 1.5, FallBack = true };
    public static readonly Policy HCI = CI with { Name = "H-C+I+L2+", Detour = Detour.Search, Delay = 0.5, FallBack = true };

    /// <summary>Unchanged SP2 controls.</summary>
    public static readonly Policy[] Controls = [Policy.A, Policy.C, Policy.L2, Policy.HCL2];

    public static readonly Policy[] Main = [.. Controls, P, D, W, F, CI, PI, Search, HP, HW];

    public static readonly Policy[] Variants =
        [Policy.B1, Policy.CPredict, PShort, PLong, PSnapshot, DExact, DNoMargin, DNoBias, DShort, DLong, DStationary, DFull, FAlign, CI100, CI600, PI100, PI600, HCI];
}
