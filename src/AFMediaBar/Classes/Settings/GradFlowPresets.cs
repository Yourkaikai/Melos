// Palette and motion presets adapted from GradFlow 0.4.0, Meer Bahadin, MIT. See Resources/Shaders/GradFlow-LICENSE.txt.
namespace AFMediaBar.Classes.Settings;

/// <summary>材质设置中可选的 GradFlow 配色与动效预设。 / GradFlow palette and motion presets available in material settings.</summary>
public static class GradFlowPresets
{
    public static IReadOnlyList<GradFlowPreset> All { get; } =
    [
        new("Cosmic","#4632DC","#A096FF","#06061C",0.4,1.2,0.1),
        new("Matrix","#042C30","#02080E","#28E6B4",0.8,1,0.12),
        new("Electric","#0E52FF","#82DCFF","#FFFFFF",0.9,2,0.16),
        new("Inferno","#0A103C","#FF6E1E","#FFE1B4",0.9,1.1,0.2),
        new("Mystic","#AAAAFF","#06061E","#2828A0",0.7,1.8,0.16),
        new("Cyber","#1446E6","#04081E","#6EDCFF",0.9,2,0.2),
        new("Neon","#FF5A14","#080A1E","#1E5AFF",0.6,1.6,0.18),
        new("Plasma","#FF5014","#28040A","#FFBE5A",0.6,1.2,0.18),
        new("Dream","#6EA5FF","#FFC8A0","#F0EEFF",0.5,1,0.06),
        new("Borealis","#3CDCC8","#04081E","#466EFF",0.5,1.2,0.1),
        new("Magma","#FF5A14","#080A24","#FFE1AA",0.6,1.2,0.14),
        new("Lagoon","#1496BE","#042850","#BEFFF5",0.6,1.0,0.08),
        new("Andromeda","#3246E6","#060618","#FF8C46",0.5,1.0,0.1),
        new("Cathedral","#FF963C","#080C28","#FFECC8",0.6,1.0,0.12),
        new("Atlas","#1846BE","#081440","#FFAA5A",0.5,1.0,0.06),
        new("Reeded","#1E50EB","#060E38","#FF7832",0.6,1.0,0.1),
        new("Maelstrom","#1E3CC8","#06081E","#96D7FF",0.5,1.0,0.12),
        new("Newsprint","#101840","#F3ECDE","#F0501E",0.6,1.0,0.0),
        new("Spectrum","#FF5A1E","#285AFF","#78D2FF",0.5,1.0,0.1),
        new("Sahara","#F4843E","#1A1032","#FFE2B0",0.6,1.0,0.14),
        new("Twilight","#5B3DF5","#05040E","#F4ECFF",0.5,1.0,0.12),
        new("Mono","#EBEBEB","#0A0A0A","#787878",0.5,1.4,0.18),
    ];
}
