using System.Windows;

namespace RbxMultiGui;

public partial class MemoryWindow : Window
{
    readonly AccountRow _row;

    // 0 = no limit. Valid only after ShowDialog() returned true.
    public int ResultMb { get; private set; }
    public bool ResultApplyAll => ApplyAll.IsChecked == true;

    public MemoryWindow(AccountRow row, int currentMb)
    {
        InitializeComponent();
        _row = row;
        Subtitle.Text = $"Physical RAM for {row.Name}.";
        NoLimit.IsChecked = currentMb <= 0;
        Mb.Value = currentMb > 0 ? Math.Clamp(currentMb, MemoryLimiter.MinMb, MemoryLimiter.MaxMb) : 2048;
        TrimBtn.IsEnabled = row.IsRunning;
        Sync();
    }

    void Sync()
    {
        bool none = NoLimit.IsChecked == true;
        Mb.IsEnabled = !none;
        Readout.Text = none ? "No limit" : $"{(int)Mb.Value} MB";
    }

    void NoLimit_Click(object sender, RoutedEventArgs e) => Sync();
    void Mb_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (Readout != null && NoLimit != null) Sync();
    }

    void Trim_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_row.Process is { } p && _row.IsRunning) { MemoryLimiter.Trim(p); Show("Memory cleared.", AccountRow.Good); }
            else Show("Client is not running.", AccountRow.Warn);
        }
        catch (Exception ex) { Show("Could not clear memory: " + ex.Message, AccountRow.Bad); }
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        ResultMb = NoLimit.IsChecked == true ? 0 : (int)Mb.Value;
        DialogResult = true;
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    void Show(string text, System.Windows.Media.Brush brush)
    {
        Msg.Text = text;
        Msg.Foreground = brush;
    }
}
