using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ClipboardPal.Core.Models;

/// <summary>Spacing and visible excerpt size within the chosen panel view.</summary>
public enum CardDensity { Compact, Comfortable, Spacious }

/// <summary>Visual emphasis for panel actions, without changing their behavior.</summary>
public enum PanelEffects { Off, Subtle, Standard, Atmospheric }

public sealed partial class AppSettings
{
    [ObservableProperty] public partial CardDensity CardDensity { get; set; }
    [ObservableProperty, JsonIgnore] public partial PanelEffects PanelEffects { get; set; }

    // Existing readers reject unknown enum names. Keep the legacy intensity and store the
    // extra artwork as an additive flag. An explicit quiet mode wins in either JSON order.
    [JsonInclude, JsonPropertyName(nameof(PanelEffects))]
    internal PanelEffects StoredPanelEffects
    {
        get => PanelEffects == PanelEffects.Atmospheric ? PanelEffects.Standard : PanelEffects;
        set => PanelEffects = value == PanelEffects.Standard && AmbientPanelArtwork ? PanelEffects.Atmospheric : value;
    }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal bool AmbientPanelArtwork
    {
        get => PanelEffects == PanelEffects.Atmospheric;
        set
        {
            if (PanelEffects is PanelEffects.Standard or PanelEffects.Atmospheric)
            {
                PanelEffects = value ? PanelEffects.Atmospheric : PanelEffects.Standard;
            }
        }
    }
}
