namespace RevolutionaryWebApp.Shared.Models.Pages;

using System;

/// <summary>
///   Bits correspond to the values of the Stage enum in Thrive.
/// </summary>
[Flags]
public enum ThriveopediaStages
{
    Unrestricted = 0,
    Microbe = 1 << 0,
    Multicellular = 1 << 1,
    Macroscopic = 1 << 2,
    Aware = 1 << 3,
    Awakening = 1 << 4,
    Society = 1 << 5,
    Industrial = 1 << 6,
    Space = 1 << 7,
    Ascension = 1 << 8,
}
