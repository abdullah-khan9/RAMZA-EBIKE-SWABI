using System;
using System.Windows;
using System.Windows.Controls;
using Ramza_EBike_Swabi.Views.Pages.Components;
using Ramza_EBike_Swabi.Views.Windows;
using Ramza_EBike_Swabi.Services; // ← ADD KARO

namespace Ramza_EBike_Swabi.Views.Pages
{
    public interface IRefreshOnReturn
    {
        void RefreshOnReturn();
    }

    public partial class MainLayout : Window
    {
        private readonly string _fullName;
        private readonly string _role;
        public InvoiceTabManagerPage? InvoiceTabManager { get; set; }

        public MainLayout(string fullName, string role)
        {
            InitializeComponent();
            _fullName = fullName;
            _role = role;
            NavbarControl.Username = $"{_fullName} ({_role})";
            NavbarControl.LogoutClicked -= Navbar_LogoutClicked;
            NavbarControl.LogoutClicked += Navbar_LogoutClicked;
            // Frame ki apni history band, back sirf GoBack() se hoga
            MainFrame.Navigated += (_, __) => { while (MainFrame.CanGoBack) MainFrame.RemoveBackEntry(); };
            Navigate(new DashboardPage(this));
        }

        private readonly System.Collections.Generic.Stack<Page> _history = new();
        private Page? _current;

        public void Navigate(Page page)
        {
            if (page == null || page == _current) return;

            if (page is DashboardPage) _history.Clear();
            else if (_current != null) _history.Push(_current);

            _current = page;
            MainFrame.Navigate(page);
        }

        // Pichhle page par wapas, aur us ka data dobara load
        public void GoBack()
        {
            _current = _history.Count > 0 ? _history.Pop() : new DashboardPage(this);
            MainFrame.Navigate(_current);
            (_current as IRefreshOnReturn)?.RefreshOnReturn();
        }

        private void Navbar_LogoutClicked(object? sender, EventArgs e)
        {
            var confirm = MessageBox.Show(
                "Are you sure you want to log out?",
                "Logout",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
            var loginWindow = new LoginWindow();
            loginWindow.Show();
            this.Close();
        }

        // ← ADD KARO
        private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            await UpdaterService.CheckForUpdatesManualAsync();
        }
    }
}