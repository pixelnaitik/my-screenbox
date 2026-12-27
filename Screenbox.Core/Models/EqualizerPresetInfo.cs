using System.Collections.Generic;

namespace Screenbox.Core.Models;

/// <summary>
/// Engine-neutral description of a 10-band audio equalizer preset.
/// </summary>
public sealed record EqualizerPresetInfo(int Index, string Name, float PreAmp, IReadOnlyList<float> Bands);
