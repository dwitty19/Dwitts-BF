using System.Windows;
using RbxMulti;

namespace RbxMultiGui;

public partial class AddAccountWindow : Window
{
    public AddAccountWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => NameBox.Focus();
    }

    void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    async void Save_Click(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        string cookie = CookieBox.Password.Trim().Trim('"');
        if (name.Length == 0 || cookie.Length == 0) { Show("Enter a name and the cookie.", AccountRow.Bad); return; }

        SaveBtn.IsEnabled = false;
        Show("Checking the cookie with Roblox…", AccountRow.Idle);
        try
        {
            var (id, robloxName) = await RobloxAuth.WhoAmIAsync(cookie, CancellationToken.None);
            var all = AccountStore.Load();
            all.RemoveAll(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            all.Add(new Account(name, AccountStore.Protect(cookie)));
            AccountStore.Save(all);
            CookieBox.Clear();
            Show($"Stored '{name}' → Roblox user {robloxName} (id {id})", AccountRow.Good);
            await Task.Delay(900);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            Show("Not stored: " + ex.Message, AccountRow.Bad);
            SaveBtn.IsEnabled = true;
        }
    }

    void Show(string text, System.Windows.Media.Brush brush)
    {
        Msg.Text = text;
        Msg.Foreground = brush;
    }
}
