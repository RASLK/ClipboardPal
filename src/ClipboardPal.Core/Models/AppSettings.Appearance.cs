using CommunityToolkit.Mvvm.ComponentModel;

namespace ClipboardPal.Core.Models;

/// <summary>Spacing and visible excerpt size within the chosen panel view.</summary>
public enum CardDensity { Compact, Comfortable, Spacious }

/// <summary>Visual emphasis for panel actions, without changing their behavior.</summary>
public enum PanelEffects { Off, Subtle, Standard }

public sealed partial class AppSettings
{
    [ObservableProperty] public partial CardDensity CardDensity { get; set; }
    [ObservableProperty] public partial PanelEffects PanelEffects { get; set; }
}
