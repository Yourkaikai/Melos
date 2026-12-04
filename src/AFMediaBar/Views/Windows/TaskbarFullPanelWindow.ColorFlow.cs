namespace AFMediaBar.Views.Windows;

public partial class TaskbarFullPanelWindow
{
    private void UpdatePanelGlowFlow() => UpdatePlaybackMotion();

    private void StopPanelGlowFlowForClose()
    {
        PanelGradFlow?.Stop();
    }
}
