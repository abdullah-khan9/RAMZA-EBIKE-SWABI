using ClosedXML.Excel;
using Microsoft.Win32;
using Ramza_EBike_Swabi.Models;
using Ramza_EBike_Swabi.Services;
using Ramza_EBike_Swabi.Services.Pdf;
using Ramza_EBike_Swabi.Views.Windows;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ramza_EBike_Swabi.Views.Pages
{
    // ── ViewModel wrapper ────────────────────────────────────────────────────
    public class CustomerDueRow
    {
        private readonly CustomerInvoice _invoice;
        public CustomerDueRow(CustomerInvoice invoice) => _invoice = invoice;

        // Forwarded properties
        public int CustomerInvoiceId => _invoice.CustomerInvoiceId;
        public Customer Customer => _invoice.Customer;
        public decimal NetBill => _invoice.NetBill;
        public decimal AmountPaid => _invoice.AmountPaid;
        public decimal RemainingBalance => _invoice.RemainingBalance;
        public DateTime? DueDate => _invoice.DueDate;
        public string Status => _invoice.Status;
        public CustomerInvoice Original => _invoice;

        // ── Computed display properties ──────────────────────────────────────

        public bool HasDueDate => _invoice.DueDate.HasValue;

        public bool IsDueToday =>
            _invoice.DueDate.HasValue &&
            _invoice.DueDate.Value.Date == DateTime.Today;

        public bool IsOverdue =>
            _invoice.DueDate.HasValue &&
            _invoice.DueDate.Value.Date < DateTime.Today;

        public string DueDateDisplay
        {
            get
            {
                if (!_invoice.DueDate.HasValue) return "—";
                if (IsDueToday) return "🔔 Today";
                if (IsOverdue) return $"⚠ {_invoice.DueDate.Value:dd MMM yy}";
                return _invoice.DueDate.Value.ToString("dd MMM yyyy");
            }
        }

        public string DueDateColor
        {
            get
            {
                if (IsDueToday) return "#E67E22";   // orange
                if (IsOverdue) return "#E74C3C";    // red
                return "#27AE60";                    // green — future date
            }
        }

        public string DueDateFontWeight =>
            (IsDueToday || IsOverdue) ? "Bold" : "Normal";
    }

    // ── ViewModel wrapper — Instalment Plans tab ────────────────────────────
    public class InstalmentCustomerRow
    {
        public int CustomerInvoiceId { get; set; }
        public string CustomerName { get; set; } = "-";
        public string Contact { get; set; } = "-";
        public string InvoiceRef { get; set; } = "-";
        public int InstalmentNumber { get; set; }
        public decimal AmountDue { get; set; }
        public DateTime InstalmentDueDate { get; set; }
        public string Status { get; set; } = "Pending";
        public decimal PlanRemaining { get; set; }
        public CustomerInvoice? InvoiceObj { get; set; }
        public CustomerInvoice? FullInvoice { get; set; }   // Items ke sath, search ke liye
        public bool IsCompleted => Status == "Completed";

        public string InstalmentLabel => IsCompleted ? "—" : $"#{InstalmentNumber}";
        public string AmountDueDisplay => IsCompleted ? "—" : AmountDue.ToString("N0");
        public string PlanRemainingDisplay => $"₨ {PlanRemaining:N0}";

        public bool IsDueToday => !IsCompleted && InstalmentDueDate.Date == DateTime.Today;
        public bool IsOverdue => !IsCompleted && InstalmentDueDate.Date < DateTime.Today;

        public string DueDateDisplay
        {
            get
            {
                if (IsCompleted) return "—";
                if (IsDueToday) return "🔔 Today";
                if (IsOverdue) return $"⚠ {InstalmentDueDate:dd MMM yy}";
                return InstalmentDueDate.ToString("dd MMM yyyy");
            }
        }

        public string StatusDisplay => Status switch
        {
            "Completed" => PlanRemaining > 0 ? "⚠ Balance Due" : "✅ Completed",
            "Overdue" => "⚠ Overdue",
            "Partially Paid" => "🟡 Partial",
            _ => "🕐 Pending"
        };

        public string RowBg => Status switch
        {
            "Overdue" => "#FFF5F5",
            "Partially Paid" => "#FFFBEA",
            _ => "White"
        };
    }

    // ── Page code-behind ─────────────────────────────────────────────────────
    public partial class CustomerDuesPage : Page, IRefreshOnReturn
    {
        public void RefreshOnReturn() => _ = LoadAsync();

        private readonly InvoiceService _service = new();
        private List<CustomerDueRow> _allDues = new();
        private List<CustomerDueRow> _allSimple = new();
        private bool _showingSimple = true;
        private readonly HashSet<int> _notifiedIds = new();
        private readonly InstalmentService _instalmentService = new();

        // ✅ Instalment Plans tab state
        private List<InstalmentCustomerRow> _instalmentRows = new();
        private bool _showingInstalments = false;

        public CustomerDuesPage()
        {
            try
            {
                InitializeComponent();
                _ = LoadAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"An error occurred while opening the Customer Dues page:\n\n{ex}",
                    "Page Load Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ── Load ─────────────────────────────────────────────────────────────
        private async Task LoadAsync()
        {
            try
            {
                await _instalmentService.RefreshStatusesAsync();

                var list = await _service.GetAllInvoicesAsync();

                // ✅ Simple Dues tab = only invoices that DON'T have an instalment plan.
                // Instalment-plan customers are shown exclusively in the Instalment Plans
                // tab (loaded below) — the two tabs no longer overlap.
                var instalmentInvoiceIds = await _instalmentService.GetInstalmentInvoiceIdsAsync();

                _allDues = list
                    .Where(i => i.RemainingBalance > 0 && !instalmentInvoiceIds.Contains(i.CustomerInvoiceId))
                    .Select(i => new CustomerDueRow(i))
                    .ToList();

                // Simple Customers = poori payment ho chuki, koi instalment plan nahi
                _allSimple = list
                    .Where(i => i.RemainingBalance <= 0 && !instalmentInvoiceIds.Contains(i.CustomerInvoiceId))
                    .Select(i => new CustomerDueRow(i))
                    .ToList();

                ApplyFilter();
                ShowDueNotifications();

                await LoadInstalmentCustomersAsync();
            }
            catch (Exception ex)
            {
                // ✅ Prevent a hard app crash on an unhandled load error — show the real
                // exception instead so it can be diagnosed precisely.
                MessageBox.Show(
                    $"An error occurred while loading the Customer Dues page:\n\n{ex}",
                    "Load Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ── Instalment Plans tab ─────────────────────────────────────────────
        private async Task LoadInstalmentCustomersAsync()
        {
            try
            {
                var due = await _instalmentService.GetDueInstalmentsAsync();

                _instalmentRows = due
                    .GroupBy(i => i.CustomerInvoiceId)
                    .Select(g =>
                    {
                        var next = g.OrderBy(i => i.DueDate).First();
                        decimal planRemaining = g.Sum(i => i.Amount - i.PaidAmount);
                        return new InstalmentCustomerRow
                        {
                            CustomerInvoiceId = g.Key,
                            CustomerName = next.Invoice?.Customer?.Name ?? "-",
                            Contact = next.Invoice?.Customer?.Contact ?? "-",
                            InvoiceRef = $"INV-{g.Key:D4}",
                            InstalmentNumber = next.InstalmentNumber,
                            AmountDue = next.Amount - next.PaidAmount,
                            InstalmentDueDate = next.DueDate,
                            Status = next.Status,
                            PlanRemaining = planRemaining,
                            InvoiceObj = next.Invoice
                        };
                    })
                    .OrderBy(r => r.InstalmentDueDate)
                    .ToList();

                // Jin ki saari qistein ada ho chuki hain woh bhi list mein hon
                var all = await _service.GetAllInvoicesAsync();
                var planIds = await _instalmentService.GetInstalmentInvoiceIdsAsync();
                var byId = all.ToDictionary(i => i.CustomerInvoiceId);

                foreach (var r in _instalmentRows)
                    r.FullInvoice = byId.GetValueOrDefault(r.CustomerInvoiceId);

                var activeIds = _instalmentRows.Select(r => r.CustomerInvoiceId).ToHashSet();
                _instalmentRows.AddRange(all
                    .Where(i => planIds.Contains(i.CustomerInvoiceId) && !activeIds.Contains(i.CustomerInvoiceId))
                    .Select(i => new InstalmentCustomerRow
                    {
                        CustomerInvoiceId = i.CustomerInvoiceId,
                        CustomerName = i.Customer?.Name ?? "-",
                        Contact = i.Customer?.Contact ?? "-",
                        InvoiceRef = $"INV-{i.CustomerInvoiceId:D4}",
                        Status = "Completed",
                        PlanRemaining = i.RemainingBalance,
                        InvoiceObj = i,
                        FullInvoice = i
                    }));

                ApplyFilter();
                ShowInstalmentNotifications();
                UpdateInstalmentBadge();
            }
            catch (Exception ex)
            {
                // ✅ Don't let an Instalment-tab load failure take down the whole page/app —
                // the "All Dues" tab should still work even if this part fails.
                MessageBox.Show(
                    $"An error occurred while loading the Instalment Plans tab:\n\n{ex}",
                    "Instalments Load Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ShowInstalmentNotifications()
        {
            var dueToday = _instalmentRows.Where(r => r.IsDueToday).ToList();
            var overdue = _instalmentRows.Where(r => r.IsOverdue).ToList();

            var parts = new List<string>();
            if (dueToday.Count > 0)
                parts.Add($"{dueToday.Count} instalment{(dueToday.Count > 1 ? "s" : "")} due TODAY");
            if (overdue.Count > 0)
                parts.Add($"{overdue.Count} OVERDUE instalment{(overdue.Count > 1 ? "s" : "")}");

            lblInstalmentNotificationTitle.Text = "📅  " + string.Join("  |  ", parts);
            lblInstalmentNotificationTitle.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            lstInstalmentDue.ItemsSource = dueToday.Concat(overdue).ToList();
            UpdateBell();
        }

        // ── Bell icon ka number ──────────────────────────────────────────────
        private void UpdateBell()
        {
            int dues = _allDues.Count(r => r.IsDueToday || r.IsOverdue);
            int total = dues + _instalmentRows.Count(r => r.IsDueToday || r.IsOverdue);

            txtBellCount.Text = total.ToString();
            badgeBell.Background = new SolidColorBrush(total > 0
                ? Color.FromRgb(0xE7, 0x4C, 0x3C) : Color.FromRgb(0x95, 0xA5, 0xA6));
            lblNoNotification.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
            btnNotifyAll.Visibility = dues > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateInstalmentBadge()
        {
            int count = _instalmentRows.Count(r => r.IsDueToday || r.IsOverdue);
            if (count > 0)
            {
                txtInstalmentCount.Text = count.ToString();
                badgeInstalmentCount.Visibility = Visibility.Visible;
            }
            else
            {
                badgeInstalmentCount.Visibility = Visibility.Collapsed;
            }
        }

        // ── Tab switching ─────────────────────────────────────────────────────
        private void TabSimple_Click(object sender, RoutedEventArgs e) => ShowTab(true, false);
        private void TabAllDues_Click(object sender, RoutedEventArgs e) => ShowTab(false, false);

        private async void TabInstalments_Click(object sender, RoutedEventArgs e)
        {
            ShowTab(false, true);
            await LoadInstalmentCustomersAsync();
        }

        private void ShowTab(bool simple, bool instalments)
        {
            _showingSimple = simple;
            _showingInstalments = instalments;
            dgSimple.Visibility = simple ? Visibility.Visible : Visibility.Collapsed;
            dgDues.Visibility = !simple && !instalments ? Visibility.Visible : Visibility.Collapsed;
            dgInstalmentCustomers.Visibility = instalments ? Visibility.Visible : Visibility.Collapsed;
            SetTabButtonStyle(btnTabSimple, simple);
            SetTabButtonStyle(btnTabAllDues, !simple && !instalments);
            SetTabButtonStyle(btnTabInstalments, instalments);
            UpdateCount();
        }

        private static void SetTabButtonStyle(Button button, bool active)
        {
            button.Background = new SolidColorBrush(active
                ? Color.FromRgb(0x2B, 0x57, 0x9A) : Color.FromRgb(0xE0, 0xE6, 0xED));
            button.Foreground = active
                ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44));
        }

        private void UpdateCount()
        {
            var grid = _showingSimple ? dgSimple : _showingInstalments ? dgInstalmentCustomers : dgDues;
            lblFilterCount.Text = $"{grid.Items.Count} record(s)";
        }

        // ── History (Instalment Plans tab) ───────────────────────────────────
        private async void InstalmentHistory_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not InstalmentCustomerRow row) return;
            if (row.InvoiceObj == null) return;

            var win = new PaymentHistoryWindow(row.InvoiceObj)
            {
                Owner = Window.GetWindow(this)
            };
            win.ShowDialog();

            // ✅ Reload both tabs if a payment was edited/deleted — keeps invoice,
            // instalment, and account balances consistent everywhere they're linked.
            if (win.WasModified)
                await LoadAsync();
        }

        // ── View Plan (Instalment Plans tab) ─────────────────────────────────
        private async void ViewInstalmentPlan_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not InstalmentCustomerRow row) return;
            if (row.InvoiceObj == null) return;

            var win = new InstalmentDetailWindow(row.InvoiceObj)
            {
                Owner = Window.GetWindow(this)
            };
            win.ShowDialog();

            if (win.WasModified)
            {
                await LoadAsync();
            }
        }

        // ── Edit / PDF (Instalment tab) ──────────────────────────────────────
        private void InstalmentEdit_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is InstalmentCustomerRow { FullInvoice: { } invoice })
                OpenForEdit(invoice);
        }

        private void InstalmentPdf_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is InstalmentCustomerRow { FullInvoice: { } invoice })
                InvoicePdfService.Generate(invoice);
        }

        // ── WhatsApp reminder (Instalment Plans tab) ─────────────────────────
        private void NotifyInstalment_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not InstalmentCustomerRow row) return;

            if (row.IsCompleted)
            {
                MessageBox.Show("Is plan ki koi qist pending nahi hai.",
                    "WhatsApp Reminder", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                $"Send WhatsApp instalment reminder to:\n\n" +
                $"  Customer    : {row.CustomerName}\n" +
                $"  Contact     : {row.Contact}\n" +
                $"  Instalment  : #{row.InstalmentNumber}\n" +
                $"  Amount Due  : ₨ {row.AmountDue:N0}\n" +
                $"  Due Date    : {row.DueDateDisplay}",
                "Send WhatsApp Reminder",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm == MessageBoxResult.Yes)
                OpenWhatsAppInstalment(row);
        }

        private static void OpenWhatsAppInstalment(InstalmentCustomerRow row)
        {
            string raw = row.Contact ?? "";
            string phone = raw
                .Replace(" ", "").Replace("-", "")
                .Replace("(", "").Replace(")", "")
                .Trim();

            if (phone.StartsWith("0") && phone.Length >= 10)
                phone = "92" + phone[1..];
            if (!phone.StartsWith("92") && phone.Length == 10)
                phone = "92" + phone;

            string dueDate = row.InstalmentDueDate.ToString("dd MMM yyyy");
            string amount = row.AmountDue.ToString("N0");

            string message =
                "🌟 *بِسْمِ اللہِ الرَّحْمٰنِ الرَّحِیْم* 🌟" + "\n\n" +
                "السلام علیکم و رحمۃ اللہ و برکاتہ،" + "\n\n" +
                $"محترم *{row.CustomerName}* صاحب،" + "\n\n" +
                "آپ کو مودبانہ اطلاع دی جاتی ہے کہ" + "\n" +
                "*صوابی انٹرپرائزز* کی جانب سے" + "\n" +
                $"آپ کی قسط نمبر *{row.InstalmentNumber}* واجب الادا ہے۔" + "\n\n" +
                "🧾 *انوائس نمبر*" + "\n" +
                $"     {row.InvoiceRef}" + "\n\n" +
                "💰 *قسط کی رقم*" + "\n" +
                $"     روپے *{amount}*" + "\n\n" +
                "📅 *ادائیگی کی تاریخ*" + "\n" +
                $"     *{dueDate}*" + "\n\n" +
                "⚠️ براہ کرم مقررہ تاریخ تک رقم ادا فرمائیں۔" + "\n\n" +
                "🏪 *صوابی انٹرپرائزز*" + "\n" +
                "جزاک اللہ خیر 🤲";

            string encoded = Uri.EscapeDataString(message);
            string url = $"https://wa.me/{phone}?text={encoded}";

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"WhatsApp نہیں کھل سکا۔\n\nخرابی: {ex.Message}",
                    "WhatsApp خرابی",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        // ── Notification banner ───────────────────────────────────────────────
        private void ShowDueNotifications()
        {
            var dueToday = _allDues
                .Where(r => r.IsDueToday)
                .Select(r => r.Original)
                .ToList();

            var overdue = _allDues
                .Where(r => r.IsOverdue)
                .Select(r => r.Original)
                .ToList();

            var parts = new List<string>();
            if (dueToday.Count > 0)
                parts.Add($"{dueToday.Count} payment{(dueToday.Count > 1 ? "s" : "")} due TODAY");
            if (overdue.Count > 0)
                parts.Add($"{overdue.Count} OVERDUE payment{(overdue.Count > 1 ? "s" : "")}");

            lblDueNotificationTitle.Text = "⚠  " + string.Join("  |  ", parts);
            lstDueToday.ItemsSource = dueToday.Concat(overdue).ToList();
            lblDueNotificationTitle.Visibility = parts.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateBell();
        }

        // ── WhatsApp All (banner button) ──────────────────────────────────────
        private void NotifyAll_Click(object sender, RoutedEventArgs e)
        {
            popNotifications.IsOpen = false;

            var targets = _allDues
                .Where(r => (r.IsDueToday || r.IsOverdue) &&
                             !_notifiedIds.Contains(r.CustomerInvoiceId))
                .Select(r => r.Original)
                .ToList();

            if (targets.Count == 0)
            {
                MessageBox.Show(
                    "All due/overdue customers have already been notified this session.",
                    "Nothing to send",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                $"Send WhatsApp reminders to {targets.Count} customer(s)?\n\n" +
                string.Join("\n", targets.Select(i =>
                    $"  • {i.Customer?.Name}  ({i.Customer?.Contact})  —  ₨ {i.RemainingBalance:N0}")),
                "Confirm WhatsApp Reminders",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            foreach (var inv in targets)
            {
                OpenWhatsApp(inv);
                _notifiedIds.Add(inv.CustomerInvoiceId);
                System.Threading.Thread.Sleep(700);
            }
        }

        // ── WhatsApp single row (📲 button) ───────────────────────────────────
        private void Notify_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not CustomerDueRow row) return;

            var confirm = MessageBox.Show(
                $"Send a WhatsApp payment reminder to:\n\n" +
                $"  Customer  : {row.Customer?.Name}\n" +
                $"  Contact   : {row.Customer?.Contact}\n" +
                $"  Remaining : ₨ {row.RemainingBalance:N0}\n" +
                $"  Due Date  : {row.DueDateDisplay}",
                "Send WhatsApp Reminder",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm == MessageBoxResult.Yes)
            {
                OpenWhatsApp(row.Original);
                _notifiedIds.Add(row.CustomerInvoiceId);
            }
        }

        // ── Core WhatsApp helper ──────────────────────────────────────────────
        private static void OpenWhatsApp(CustomerInvoice invoice)
        {
            string raw = invoice.Customer?.Contact ?? "";

            string phone = raw
                .Replace(" ", "")
                .Replace("-", "")
                .Replace("(", "")
                .Replace(")", "")
                .Trim();

            if (phone.StartsWith("0") && phone.Length >= 10)
                phone = "92" + phone[1..];

            if (!phone.StartsWith("92") && phone.Length == 10)
                phone = "92" + phone;

            string dueDate = invoice.DueDate.HasValue
                ? invoice.DueDate.Value.ToString("dd MMM yyyy")
                : "جلد از جلد";
            string customerName = invoice.Customer?.Name ?? "محترم";
            string invoiceNo = $"INV-{invoice.CustomerInvoiceId:D4}";
            string remaining = invoice.RemainingBalance.ToString("N0");

            string message =
                "🌟 *بِسْمِ اللہِ الرَّحْمٰنِ الرَّحِیْم* 🌟" + "\n\n" +
                "السلام علیکم و رحمۃ اللہ و برکاتہ،" + "\n\n" +
                $"محترم *{customerName}* صاحب،" + "\n\n" +
                "آپ کو مودبانہ اطلاع دی جاتی ہے کہ" + "\n" +
                "*صوابی انٹرپرائزز* کی جانب سے" + "\n" +
                "آپ کی درج ذیل رقم واجب الادا ہے۔" + "\n\n" +
                "🧾 *انوائس نمبر*" + "\n" +
                $"     {invoiceNo}" + "\n\n" +
                "💰 *واجب الادا رقم*" + "\n" +
                $"     روپے *{remaining}*" + "\n\n" +
                "📅 *ادائیگی کی آخری تاریخ*" + "\n" +
                $"     *{dueDate}*" + "\n\n" +
                "⚠️ *اہم گزارش*" + "\n" +
                "براہ کرم مقررہ تاریخ تک رقم ادا فرمائیں" + "\n" +
                "تاکہ کسی قسم کی پریشانی سے بچا جا سکے۔" + "\n\n" +
                "✅ اگر ادائیگی ہو چکی ہے تو" + "\n" +
                "اس پیغام کو نظر انداز فرمائیں۔" + "\n\n" +
                "📞 مزید معلومات کے لیے ہم سے رابطہ کریں۔" + "\n\n" +
                "🏪 *صوابی انٹرپرائزز*" + "\n" +
                "📍 *صوابی*" + "\n\n" +
                "جزاک اللہ خیر 🤲";

            string encoded = Uri.EscapeDataString(message);
            string url = $"https://wa.me/{phone}?text={encoded}";

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    $"WhatsApp نہیں کھل سکا۔\n\n" +
                    $"براہ کرم یقینی بنائیں کہ براؤزر انسٹال ہے۔\n\n" +
                    $"خرابی: {ex.Message}",
                    "WhatsApp خرابی",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        // ── Search ────────────────────────────────────────────────────────────
        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
            => ApplyFilter();

        private void Search_Click(object sender, RoutedEventArgs e)
            => ApplyFilter();

        private void DateFilter_Changed(object sender, SelectionChangedEventArgs e)
            => ApplyFilter();

        private void ClearDates_Click(object sender, RoutedEventArgs e)
        {
            dpFrom.SelectedDate = null;
            dpTo.SelectedDate = null;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            string q = SearchBox.Text.Trim();

            bool Has(string? value) =>
                value?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;

            bool Match(CustomerInvoice? i)
            {
                if (i == null) return q.Length == 0;
                if (dpFrom.SelectedDate is DateTime from && i.InvoiceDate.Date < from.Date) return false;
                if (dpTo.SelectedDate is DateTime to && i.InvoiceDate.Date > to.Date) return false;

                return q.Length == 0 ||
                    Has(i.CustomerInvoiceId.ToString()) ||
                    Has($"INV-{i.CustomerInvoiceId:D4}") ||
                    Has(i.Customer?.Name) ||
                    Has(i.Customer?.CNIC) ||
                    i.Items.Any(b => Has(b.MotorNumber) || Has(b.ChassisNumber));
            }

            dgSimple.ItemsSource = _allSimple.Where(r => Match(r.Original)).ToList();
            dgDues.ItemsSource = _allDues.Where(r => Match(r.Original)).ToList();
            dgInstalmentCustomers.ItemsSource = _instalmentRows.Where(r => Match(r.FullInvoice)).ToList();
            UpdateCount();
        }

        // ── Navigation ────────────────────────────────────────────────────────
        private void Back_Click(object sender, RoutedEventArgs e)
        {
            if (Window.GetWindow(this) is MainLayout layout)
                layout.Navigate(new DashboardPage(layout));
        }

        // ── PDF ───────────────────────────────────────────────────────────────
        private void Pdf_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is CustomerDueRow row)
                InvoicePdfService.Generate(row.Original);
        }

        // ── Edit ──────────────────────────────────────────────────────────────
        private void Edit_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is CustomerDueRow row)
                OpenForEdit(row.Original);
        }

        private void OpenForEdit(CustomerInvoice invoice)
        {
            var layout = Window.GetWindow(this) as MainLayout;
            if (layout != null)
            {
                if (layout.InvoiceTabManager == null)
                    layout.InvoiceTabManager = new InvoiceTabManagerPage(layout);

                layout.Navigate(layout.InvoiceTabManager);
                _ = layout.InvoiceTabManager.OpenInvoiceForEditAsync(invoice);
            }
            else
            {
                NavigationService?.Navigate(new GenerateInvoicePage(invoice));
            }
        }

        // ── Pay ───────────────────────────────────────────────────────────────
        private async void Pay_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not CustomerDueRow row) return;

            var win = new PayDueWindow(row.Original)
            {
                Owner = Window.GetWindow(this)
            };

            if (win.ShowDialog() == true)
                await LoadAsync();
        }

        // ── History ───────────────────────────────────────────────────────────
        private async void History_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not CustomerDueRow row) return;

            var win = new PaymentHistoryWindow(row.Original)
            {
                Owner = Window.GetWindow(this)
            };
            win.ShowDialog();

            // ✅ Reload if history was edited or deleted
            if (win.WasModified)
                await LoadAsync();
        }

        private async void Instalments_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not CustomerDueRow row) return;

            var instalments = await _instalmentService.GetInstalmentsAsync(
                row.Original.CustomerInvoiceId);

            if (!instalments.Any())
            {
                MessageBox.Show(
                    "This invoice has no instalment plan.",
                    "No Instalments",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var win = new InstalmentDetailWindow(row.Original)
            {
                Owner = Window.GetWindow(this)
            };
            win.ShowDialog();

            if (win.WasModified)
                await LoadAsync();
        }

        // ── Download Excel ────────────────────────────────────────────────────
        //
        // Final column layout (18 columns, A–R):
        //
        //   Col  Letter  Header           Merge when >1 bike?
        //    1     A     Invoice #         YES  ─┐
        //    2     B     Invoice Date      YES   │  invoice-level info
        //    3     C     Customer Name     YES   │
        //    4     D     CNIC              YES   │
        //    5     E     Contact           YES  ─┘
        //    6     F     Bike Model        NO   ─┐
        //    7     G     Brand             NO    │
        //    8     H     Motor No          NO    │  per-bike rows
        //    9     I     Chassis No        NO    │
        //   10     J     Price (₨)         NO    │
        //   11     K     Qty               NO    │
        //   12     L     Total (₨)         NO    │  Price × Qty
        //   13     M     Discount (₨)      NO   ─┘
        //   14     N     Net Bill (₨)      YES  ─┐
        //   15     O     Paid (₨)          YES   │  financial summary
        //   16     P     Remaining (₨)     YES   │
        //   17     Q     Due Date          YES   │
        //   18     R     Status            YES  ─┘
        //
        private async void Download_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var rows = (dgDues.ItemsSource as List<CustomerDueRow>) ?? _allDues;
                var simpleRows = (dgSimple.ItemsSource as List<CustomerDueRow>) ?? _allSimple;
                var planRows = (dgInstalmentCustomers.ItemsSource as List<InstalmentCustomerRow>) ?? _instalmentRows;

                if (!rows.Any() && !simpleRows.Any() && !planRows.Any())
                {
                    MessageBox.Show("No records to export.", "Nothing to Download",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                var dialog = new SaveFileDialog
                {
                    Filter = "Excel File (*.xlsx)|*.xlsx",
                    FileName = $"Sales_{DateTime.Now:yyyyMMdd}.xlsx"
                };
                if (dialog.ShowDialog() != true) return;

                using var wb = new XLWorkbook();
                WriteSimpleSheet(wb.Worksheets.Add("Simple Customers"),
                    "Simple Customers Sales Report",
                    simpleRows.Select(r => r.Original).ToList());
                var ws = wb.Worksheets.Add("Customer Dues");

                // ── Palette ───────────────────────────────────────────────────
                var headerBg = XLColor.FromHtml("#2B579A");
                var headerFg = XLColor.White;
                var titleBg = XLColor.FromHtml("#1E3A6E");
                var titleFg = XLColor.White;
                var subtitleBg = XLColor.FromHtml("#D6E4F0");
                var altRowBg = XLColor.FromHtml("#F2F7FB");
                var totalBg = XLColor.FromHtml("#E8F0FE");
                var totalFg = XLColor.FromHtml("#1A237E");
                var borderColor = XLColor.FromHtml("#B0BEC5");

                const int TOTAL_COLS = 18; // A–R

                // ── Column index constants (1-based) ──────────────────────────
                const int C_INV_NO = 1;
                const int C_INV_DATE = 2;
                const int C_CUST_NAME = 3;
                const int C_CNIC = 4;
                const int C_CONTACT = 5;
                const int C_MODEL = 6;
                const int C_BRAND = 7;
                const int C_MOTOR = 8;
                const int C_CHASSIS = 9;
                const int C_PRICE = 10;
                const int C_QTY = 11;
                const int C_TOTAL = 12;
                const int C_DISCOUNT = 13;
                const int C_NET_BILL = 14;
                const int C_PAID = 15;
                const int C_REMAINING = 16;
                const int C_DUE_DATE = 17;
                const int C_STATUS = 18;

                int row = 1;

                // ── Row 1: Company Title ──────────────────────────────────────
                var titleRange = ws.Range(row, 1, row, TOTAL_COLS);
                titleRange.Merge();
                titleRange.Value = "Swabi Enterprises";
                titleRange.Style
                    .Font.SetBold(true)
                    .Font.SetFontSize(16)
                    .Font.SetFontColor(titleFg)
                    .Fill.SetBackgroundColor(titleBg)
                    .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
                    .Alignment.SetVertical(XLAlignmentVerticalValues.Center);
                ws.Row(row).Height = 28;
                row++;

                // ── Row 2: Subtitle ───────────────────────────────────────────
                var subRange = ws.Range(row, 1, row, TOTAL_COLS);
                subRange.Merge();
                subRange.Value = $"Customer Dues Report  |  As of {DateTime.Now:dd-MMM-yyyy}";
                subRange.Style
                    .Font.SetFontSize(11)
                    .Font.SetFontColor(XLColor.FromHtml("#1E3A6E"))
                    .Fill.SetBackgroundColor(subtitleBg)
                    .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
                    .Alignment.SetVertical(XLAlignmentVerticalValues.Center);
                ws.Row(row).Height = 22;
                row++;

                // ── Row 3: Generated On ───────────────────────────────────────
                var genRange = ws.Range(row, 1, row, TOTAL_COLS);
                genRange.Merge();
                genRange.Value = $"Generated on: {DateTime.Now:dd-MMM-yyyy  HH:mm}";
                genRange.Style
                    .Font.SetFontSize(9)
                    .Font.SetItalic(true)
                    .Font.SetFontColor(XLColor.Gray)
                    .Fill.SetBackgroundColor(XLColor.FromHtml("#FAFAFA"))
                    .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
                ws.Row(row).Height = 16;
                row++;

                // ── Blank spacer ──────────────────────────────────────────────
                row++;

                // ── Column Headers ────────────────────────────────────────────
                int headerRow = row;
                string[] headers =
                {
                    "Invoice #",      // 1  A
                    "Invoice Date",   // 2  B
                    "Customer Name",  // 3  C
                    "CNIC",           // 4  D
                    "Contact",        // 5  E
                    "Bike Model",     // 6  F
                    "Brand",          // 7  G
                    "Motor No",       // 8  H
                    "Chassis No",     // 9  I
                    "Price (₨)",      // 10 J
                    "Qty",            // 11 K
                    "Total (₨)",      // 12 L
                    "Discount (₨)",   // 13 M
                    "Net Bill (₨)",   // 14 N
                    "Paid (₨)",       // 15 O
                    "Remaining (₨)",  // 16 P
                    "Due Date",       // 17 Q
                    "Status"          // 18 R
                };

                for (int i = 0; i < headers.Length; i++)
                {
                    var cell = ws.Cell(row, i + 1);
                    cell.Value = headers[i];
                    cell.Style
                        .Font.SetBold(true)
                        .Font.SetFontSize(10)
                        .Font.SetFontColor(headerFg)
                        .Fill.SetBackgroundColor(headerBg)
                        .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
                        .Alignment.SetVertical(XLAlignmentVerticalValues.Center)
                        .Border.SetOutsideBorder(XLBorderStyleValues.Thin)
                        .Border.SetOutsideBorderColor(borderColor);
                }
                ws.Row(row).Height = 20;
                row++;

                // ── Data Rows ─────────────────────────────────────────────────
                int dataStartRow = row;
                bool alternate = false;

                foreach (var dueRow in rows)
                {
                    var bikeItems = dueRow.Original.Items
                        .Where(bi => !string.IsNullOrWhiteSpace(bi.MotorNumber))
                        .ToList();

                    var itemsToWrite = bikeItems.Any()
                        ? bikeItems
                        : new List<CustomerInvoiceItem> { null };

                    int firstRowOfInvoice = row;
                    int bikeCount = itemsToWrite.Count;

                    // ── Per-bike rows (cols 6–13, never merged) ───────────────
                    foreach (var bikeItem in itemsToWrite)
                    {
                        var rowBg = alternate ? altRowBg : XLColor.White;

                        decimal bikePrice = bikeItem?.Price ?? 0m;
                        int bikeQty = bikeItem?.Quantity ?? 0;
                        decimal bikeTotal = bikePrice * bikeQty;
                        // Discount is invoice-level — written in the merged columns section below

                        // Local helper: write a single per-bike cell
                        void WritePerBikeCell(int col, object val,
                            bool rightAlign = false, string fmt = null)
                        {
                            var c = ws.Cell(row, col);

                            if (val is decimal dv) c.Value = XLCellValue.FromObject(dv);
                            else if (val is int iv) c.Value = XLCellValue.FromObject(iv);
                            else c.Value = XLCellValue.FromObject(val?.ToString() ?? "");

                            c.Style
                                .Fill.SetBackgroundColor(rowBg)
                                .Font.SetFontSize(10)
                                .Border.SetOutsideBorder(XLBorderStyleValues.Thin)
                                .Border.SetOutsideBorderColor(borderColor)
                                .Alignment.SetHorizontal(rightAlign
                                    ? XLAlignmentHorizontalValues.Right
                                    : XLAlignmentHorizontalValues.Left);

                            if (fmt != null)
                                c.Style.NumberFormat.Format = fmt;
                        }

                        WritePerBikeCell(C_MODEL, bikeItem?.Model ?? "-");
                        WritePerBikeCell(C_BRAND, bikeItem?.Brand ?? "-");
                        WritePerBikeCell(C_MOTOR, bikeItem?.MotorNumber ?? "-");
                        WritePerBikeCell(C_CHASSIS, bikeItem?.ChassisNumber ?? "-");
                        WritePerBikeCell(C_PRICE, bikePrice, rightAlign: true, fmt: "#,##0");
                        WritePerBikeCell(C_QTY, bikeQty, rightAlign: true);
                        WritePerBikeCell(C_TOTAL, bikeTotal, rightAlign: true, fmt: "#,##0");
                        // C_DISCOUNT is invoice-level — written in the merged section below

                        ws.Row(row).Height = 18;
                        alternate = !alternate;
                        row++;
                    }

                    int lastRowOfInvoice = row - 1;
                    var mergeBg = firstRowOfInvoice % 2 == 0 ? XLColor.White : altRowBg;

                    // ── Helper: write a cell/range that merges when bikeCount > 1 ──
                    void WriteMergedColumn(int col, object val,
                        bool rightAlign = false, bool center = false, string fmt = null)
                    {
                        if (bikeCount > 1)
                        {
                            var rng = ws.Range(firstRowOfInvoice, col, lastRowOfInvoice, col);
                            rng.Merge();

                            if (val is decimal dv) rng.Value = dv;
                            else if (val is int iv) rng.Value = iv;
                            else rng.Value = val?.ToString() ?? "";

                            rng.Style
                                .Fill.SetBackgroundColor(mergeBg)
                                .Font.SetFontSize(10)
                                .Border.SetOutsideBorder(XLBorderStyleValues.Thin)
                                .Border.SetOutsideBorderColor(borderColor)
                                .Alignment.SetVertical(XLAlignmentVerticalValues.Center)
                                .Alignment.SetHorizontal(
                                    center ? XLAlignmentHorizontalValues.Center :
                                    rightAlign ? XLAlignmentHorizontalValues.Right :
                                                 XLAlignmentHorizontalValues.Left);

                            if (fmt != null)
                                rng.Style.NumberFormat.Format = fmt;
                        }
                        else
                        {
                            var c = ws.Cell(firstRowOfInvoice, col);

                            if (val is decimal dv) c.Value = XLCellValue.FromObject(dv);
                            else if (val is int iv) c.Value = XLCellValue.FromObject(iv);
                            else c.Value = XLCellValue.FromObject(val?.ToString() ?? "");

                            c.Style
                                .Fill.SetBackgroundColor(mergeBg)
                                .Font.SetFontSize(10)
                                .Border.SetOutsideBorder(XLBorderStyleValues.Thin)
                                .Border.SetOutsideBorderColor(borderColor)
                                .Alignment.SetHorizontal(
                                    center ? XLAlignmentHorizontalValues.Center :
                                    rightAlign ? XLAlignmentHorizontalValues.Right :
                                                 XLAlignmentHorizontalValues.Left);

                            if (fmt != null)
                                c.Style.NumberFormat.Format = fmt;
                        }
                    }

                    // Cols 1–5: invoice-level + customer info (merged when >1 bike)
                    WriteMergedColumn(C_INV_NO, dueRow.CustomerInvoiceId, center: true);
                    WriteMergedColumn(C_INV_DATE,
                        dueRow.Original.InvoiceDate.ToString("dd-MMM-yyyy"),
                        center: true);
                    WriteMergedColumn(C_CUST_NAME, dueRow.Customer?.Name ?? "-");
                    WriteMergedColumn(C_CNIC, dueRow.Customer?.CNIC ?? "-");
                    WriteMergedColumn(C_CONTACT, dueRow.Customer?.Contact ?? "-");

                    // Cols 13–18: financial summary (merged when >1 bike)
                    WriteMergedColumn(C_DISCOUNT, dueRow.Original.Discount, rightAlign: true, fmt: "#,##0");
                    WriteMergedColumn(C_NET_BILL, dueRow.NetBill, rightAlign: true, fmt: "#,##0");
                    WriteMergedColumn(C_PAID, dueRow.AmountPaid, rightAlign: true, fmt: "#,##0");
                    WriteMergedColumn(C_REMAINING, dueRow.RemainingBalance, rightAlign: true, fmt: "#,##0");
                    WriteMergedColumn(C_DUE_DATE,
                        dueRow.DueDate.HasValue
                            ? dueRow.DueDate.Value.ToString("dd-MMM-yyyy")
                            : "—",
                        center: true);
                    WriteMergedColumn(C_STATUS, dueRow.Status ?? "-", center: true);
                }

                if (row == dataStartRow) row++;   // khali list par circular SUM na bane
                int dataEndRow = row - 1;

                // ── Totals Row ────────────────────────────────────────────────
                // Label spans cols 1–9 (A–I)
                var totalLabelRange = ws.Range(row, 1, row, C_CHASSIS);
                totalLabelRange.Merge();
                totalLabelRange.Value = "GRAND TOTAL";
                totalLabelRange.Style
                    .Font.SetBold(true)
                    .Font.SetFontSize(11)
                    .Font.SetFontColor(totalFg)
                    .Fill.SetBackgroundColor(totalBg)
                    .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right)
                    .Border.SetOutsideBorder(XLBorderStyleValues.Medium)
                    .Border.SetOutsideBorderColor(XLColor.FromHtml("#2B579A"));

                // Helper: SUM formula cell in totals row
                void WriteTotalSumCell(int col, string colLetter)
                {
                    var c = ws.Cell(row, col);
                    c.FormulaA1 = $"=SUM({colLetter}{dataStartRow}:{colLetter}{dataEndRow})";
                    c.Style
                        .Font.SetBold(true)
                        .Font.SetFontSize(11)
                        .Font.SetFontColor(totalFg)
                        .Fill.SetBackgroundColor(totalBg)
                        .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right)
                        .Border.SetOutsideBorder(XLBorderStyleValues.Medium)
                        .Border.SetOutsideBorderColor(XLColor.FromHtml("#2B579A"));
                    c.Style.NumberFormat.Format = "#,##0";
                }

                // Helper: empty styled cell in totals row
                void WriteTotalEmptyCell(int col)
                {
                    ws.Cell(row, col).Style
                        .Fill.SetBackgroundColor(totalBg)
                        .Border.SetOutsideBorder(XLBorderStyleValues.Medium)
                        .Border.SetOutsideBorderColor(XLColor.FromHtml("#2B579A"));
                }

                WriteTotalEmptyCell(C_PRICE);          // J  — no unit-price total
                WriteTotalSumCell(C_QTY, "K");    // K  Qty
                WriteTotalSumCell(C_TOTAL, "L");    // L  Total
                WriteTotalSumCell(C_DISCOUNT, "M");    // M  Discount
                WriteTotalSumCell(C_NET_BILL, "N");    // N  Net Bill
                WriteTotalSumCell(C_PAID, "O");    // O  Paid
                WriteTotalSumCell(C_REMAINING, "P");    // P  Remaining
                WriteTotalEmptyCell(C_DUE_DATE);       // Q
                WriteTotalEmptyCell(C_STATUS);         // R

                ws.Row(row).Height = 22;

                // ── Column Widths ─────────────────────────────────────────────
                ws.Column(C_INV_NO).Width = 10;  // Invoice #
                ws.Column(C_INV_DATE).Width = 14;  // Invoice Date
                ws.Column(C_CUST_NAME).Width = 22;  // Customer Name
                ws.Column(C_CNIC).Width = 18;  // CNIC
                ws.Column(C_CONTACT).Width = 14;  // Contact
                ws.Column(C_MODEL).Width = 16;  // Bike Model
                ws.Column(C_BRAND).Width = 12;  // Brand
                ws.Column(C_MOTOR).Width = 16;  // Motor No
                ws.Column(C_CHASSIS).Width = 16;  // Chassis No
                ws.Column(C_PRICE).Width = 13;  // Price
                ws.Column(C_QTY).Width = 6;  // Qty
                ws.Column(C_TOTAL).Width = 14;  // Total
                ws.Column(C_DISCOUNT).Width = 13;  // Discount
                ws.Column(C_NET_BILL).Width = 14;  // Net Bill
                ws.Column(C_PAID).Width = 13;  // Paid
                ws.Column(C_REMAINING).Width = 14;  // Remaining
                ws.Column(C_DUE_DATE).Width = 14;  // Due Date
                ws.Column(C_STATUS).Width = 10;  // Status

                // ── Freeze header row ─────────────────────────────────────────
                ws.SheetView.FreezeRows(headerRow);

                // ══════════════════════════════════════════════════════════════
                // SHEET 2: Instalment Plan Customers
                // ══════════════════════════════════════════════════════════════
                if (planRows.Any())
                {
                    var ws2 = wb.Worksheets.Add("Instalment Customers");

                    // Full invoice+items for every invoice that has an instalment plan
                    var instalmentIds = planRows.Select(r => r.CustomerInvoiceId).ToHashSet();
                    var allInvoices = await _service.GetAllInvoicesAsync();
                    var instalmentInvoices = allInvoices
                        .Where(i => instalmentIds.Contains(i.CustomerInvoiceId))
                        .ToList();

                    // Quick lookup: invoice ID → its summary row (next instalment, status, etc.)
                    var summaryByInvoiceId = planRows.ToDictionary(r => r.CustomerInvoiceId);

                    const int T_INV_NO = 1, T_INV_DATE = 2, T_CUST_NAME = 3, T_CNIC = 4, T_CONTACT = 5,
                              T_MODEL = 6, T_BRAND = 7, T_MOTOR = 8, T_CHASSIS = 9,
                              T_PRICE = 10, T_QTY = 11, T_TOTAL = 12,
                              T_NET_BILL = 13, T_PAID = 14, T_PLAN_REMAINING = 15,
                              T_NEXT_INST = 16, T_INST_AMOUNT_DUE = 17, T_INST_DUE_DATE = 18, T_INST_STATUS = 19;
                    const int T_TOTAL_COLS = 19;

                    int r2 = 1;

                    var t2Range = ws2.Range(r2, 1, r2, T_TOTAL_COLS);
                    t2Range.Merge();
                    t2Range.Value = "Swabi Enterprises";
                    t2Range.Style
                        .Font.SetBold(true).Font.SetFontSize(16).Font.SetFontColor(titleFg)
                        .Fill.SetBackgroundColor(titleBg)
                        .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
                        .Alignment.SetVertical(XLAlignmentVerticalValues.Center);
                    ws2.Row(r2).Height = 28;
                    r2++;

                    var s2Range = ws2.Range(r2, 1, r2, T_TOTAL_COLS);
                    s2Range.Merge();
                    s2Range.Value = $"Instalment Plan Customers  |  As of {DateTime.Now:dd-MMM-yyyy}";
                    s2Range.Style
                        .Font.SetFontSize(11).Font.SetFontColor(XLColor.FromHtml("#1E3A6E"))
                        .Fill.SetBackgroundColor(subtitleBg)
                        .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
                        .Alignment.SetVertical(XLAlignmentVerticalValues.Center);
                    ws2.Row(r2).Height = 22;
                    r2++;

                    var g2Range = ws2.Range(r2, 1, r2, T_TOTAL_COLS);
                    g2Range.Merge();
                    g2Range.Value = $"Generated on: {DateTime.Now:dd-MMM-yyyy  HH:mm}";
                    g2Range.Style
                        .Font.SetFontSize(9).Font.SetItalic(true).Font.SetFontColor(XLColor.Gray)
                        .Fill.SetBackgroundColor(XLColor.FromHtml("#FAFAFA"))
                        .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
                    ws2.Row(r2).Height = 16;
                    r2++;
                    r2++; // spacer

                    int headerRow2 = r2;
                    string[] headers2 =
                    {
                        "Invoice #", "Invoice Date", "Customer Name", "CNIC", "Contact",
                        "Bike Model", "Brand", "Motor No", "Chassis No",
                        "Price (₨)", "Qty", "Total (₨)",
                        "Net Bill (₨)", "Total Paid (₨)", "Plan Remaining (₨)",
                        "Next Instalment", "Instalment Due (₨)", "Instalment Due Date", "Instalment Status"
                    };
                    for (int i = 0; i < headers2.Length; i++)
                    {
                        var cell = ws2.Cell(r2, i + 1);
                        cell.Value = headers2[i];
                        cell.Style
                            .Font.SetBold(true).Font.SetFontSize(10).Font.SetFontColor(headerFg)
                            .Fill.SetBackgroundColor(headerBg)
                            .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
                            .Alignment.SetVertical(XLAlignmentVerticalValues.Center)
                            .Border.SetOutsideBorder(XLBorderStyleValues.Thin)
                            .Border.SetOutsideBorderColor(borderColor);
                    }
                    ws2.Row(r2).Height = 20;
                    r2++;

                    int dataStartRow2 = r2;
                    bool alt2 = false;

                    foreach (var inv in instalmentInvoices)
                    {
                        summaryByInvoiceId.TryGetValue(inv.CustomerInvoiceId, out var summary);

                        var bikeItems2 = inv.Items
                            .Where(bi => !string.IsNullOrWhiteSpace(bi.MotorNumber))
                            .ToList();
                        var itemsToWrite2 = bikeItems2.Any()
                            ? bikeItems2
                            : new List<CustomerInvoiceItem> { null };

                        int firstRow2 = r2;
                        int bikeCount2 = itemsToWrite2.Count;

                        void WritePerBikeCell2(int col, object val, bool rightAlign = false, string fmt = null)
                        {
                            var rowBg2 = alt2 ? altRowBg : XLColor.White;
                            var c = ws2.Cell(r2, col);
                            if (val is decimal dv) c.Value = XLCellValue.FromObject(dv);
                            else if (val is int iv) c.Value = XLCellValue.FromObject(iv);
                            else c.Value = XLCellValue.FromObject(val?.ToString() ?? "");
                            c.Style
                                .Fill.SetBackgroundColor(rowBg2)
                                .Font.SetFontSize(10)
                                .Border.SetOutsideBorder(XLBorderStyleValues.Thin)
                                .Border.SetOutsideBorderColor(borderColor)
                                .Alignment.SetHorizontal(rightAlign
                                    ? XLAlignmentHorizontalValues.Right
                                    : XLAlignmentHorizontalValues.Left);
                            if (fmt != null) c.Style.NumberFormat.Format = fmt;
                        }

                        foreach (var bikeItem in itemsToWrite2)
                        {
                            decimal bikePrice2 = bikeItem?.Price ?? 0m;
                            int bikeQty2 = bikeItem?.Quantity ?? 0;
                            decimal bikeTotal2 = bikePrice2 * bikeQty2;

                            WritePerBikeCell2(T_MODEL, bikeItem?.Model ?? "-");
                            WritePerBikeCell2(T_BRAND, bikeItem?.Brand ?? "-");
                            WritePerBikeCell2(T_MOTOR, bikeItem?.MotorNumber ?? "-");
                            WritePerBikeCell2(T_CHASSIS, bikeItem?.ChassisNumber ?? "-");
                            WritePerBikeCell2(T_PRICE, bikePrice2, rightAlign: true, fmt: "#,##0");
                            WritePerBikeCell2(T_QTY, bikeQty2, rightAlign: true);
                            WritePerBikeCell2(T_TOTAL, bikeTotal2, rightAlign: true, fmt: "#,##0");

                            ws2.Row(r2).Height = 18;
                            alt2 = !alt2;
                            r2++;
                        }

                        int lastRow2 = r2 - 1;
                        var mergeBg2 = firstRow2 % 2 == 0 ? XLColor.White : altRowBg;

                        void WriteMergedColumn2(int col, object val,
                            bool rightAlign = false, bool center = false, string fmt = null)
                        {
                            if (bikeCount2 > 1)
                            {
                                var rng = ws2.Range(firstRow2, col, lastRow2, col);
                                rng.Merge();
                                if (val is decimal dv) rng.Value = dv;
                                else if (val is int iv) rng.Value = iv;
                                else rng.Value = val?.ToString() ?? "";
                                rng.Style
                                    .Fill.SetBackgroundColor(mergeBg2)
                                    .Font.SetFontSize(10)
                                    .Border.SetOutsideBorder(XLBorderStyleValues.Thin)
                                    .Border.SetOutsideBorderColor(borderColor)
                                    .Alignment.SetVertical(XLAlignmentVerticalValues.Center)
                                    .Alignment.SetHorizontal(
                                        center ? XLAlignmentHorizontalValues.Center :
                                        rightAlign ? XLAlignmentHorizontalValues.Right :
                                                     XLAlignmentHorizontalValues.Left);
                                if (fmt != null) rng.Style.NumberFormat.Format = fmt;
                            }
                            else
                            {
                                var c = ws2.Cell(firstRow2, col);
                                if (val is decimal dv) c.Value = XLCellValue.FromObject(dv);
                                else if (val is int iv) c.Value = XLCellValue.FromObject(iv);
                                else c.Value = XLCellValue.FromObject(val?.ToString() ?? "");
                                c.Style
                                    .Fill.SetBackgroundColor(mergeBg2)
                                    .Font.SetFontSize(10)
                                    .Border.SetOutsideBorder(XLBorderStyleValues.Thin)
                                    .Border.SetOutsideBorderColor(borderColor)
                                    .Alignment.SetHorizontal(
                                        center ? XLAlignmentHorizontalValues.Center :
                                        rightAlign ? XLAlignmentHorizontalValues.Right :
                                                     XLAlignmentHorizontalValues.Left);
                                if (fmt != null) c.Style.NumberFormat.Format = fmt;
                            }
                        }

                        WriteMergedColumn2(T_INV_NO, inv.CustomerInvoiceId, center: true);
                        WriteMergedColumn2(T_INV_DATE, inv.InvoiceDate.ToString("dd-MMM-yyyy"), center: true);
                        WriteMergedColumn2(T_CUST_NAME, inv.Customer?.Name ?? "-");
                        WriteMergedColumn2(T_CNIC, inv.Customer?.CNIC ?? "-");
                        WriteMergedColumn2(T_CONTACT, inv.Customer?.Contact ?? "-");

                        WriteMergedColumn2(T_NET_BILL, inv.NetBill, rightAlign: true, fmt: "#,##0");
                        WriteMergedColumn2(T_PAID, inv.AmountPaid, rightAlign: true, fmt: "#,##0");
                        WriteMergedColumn2(T_PLAN_REMAINING, inv.RemainingBalance, rightAlign: true, fmt: "#,##0");

                        WriteMergedColumn2(T_NEXT_INST,
                            summary != null ? summary.InstalmentLabel : "-", center: true);
                        WriteMergedColumn2(T_INST_AMOUNT_DUE,
                            summary?.AmountDue ?? 0m, rightAlign: true, fmt: "#,##0");
                        WriteMergedColumn2(T_INST_DUE_DATE,
                            summary != null && !summary.IsCompleted ? summary.InstalmentDueDate.ToString("dd-MMM-yyyy") : "-",
                            center: true);
                        WriteMergedColumn2(T_INST_STATUS, summary?.Status ?? "-", center: true);
                    }

                    int dataEndRow2 = r2 - 1;

                    var totalLabel2 = ws2.Range(r2, 1, r2, T_CHASSIS);
                    totalLabel2.Merge();
                    totalLabel2.Value = "GRAND TOTAL";
                    totalLabel2.Style
                        .Font.SetBold(true).Font.SetFontSize(11).Font.SetFontColor(totalFg)
                        .Fill.SetBackgroundColor(totalBg)
                        .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right)
                        .Border.SetOutsideBorder(XLBorderStyleValues.Medium)
                        .Border.SetOutsideBorderColor(XLColor.FromHtml("#2B579A"));

                    void WriteTotalSumCell2(int col, string colLetter)
                    {
                        var c = ws2.Cell(r2, col);
                        c.FormulaA1 = $"=SUM({colLetter}{dataStartRow2}:{colLetter}{dataEndRow2})";
                        c.Style
                            .Font.SetBold(true).Font.SetFontSize(11).Font.SetFontColor(totalFg)
                            .Fill.SetBackgroundColor(totalBg)
                            .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right)
                            .Border.SetOutsideBorder(XLBorderStyleValues.Medium)
                            .Border.SetOutsideBorderColor(XLColor.FromHtml("#2B579A"));
                        c.Style.NumberFormat.Format = "#,##0";
                    }
                    void WriteTotalEmptyCell2(int col)
                    {
                        ws2.Cell(r2, col).Style
                            .Fill.SetBackgroundColor(totalBg)
                            .Border.SetOutsideBorder(XLBorderStyleValues.Medium)
                            .Border.SetOutsideBorderColor(XLColor.FromHtml("#2B579A"));
                    }

                    WriteTotalEmptyCell2(T_PRICE);
                    WriteTotalSumCell2(T_QTY, "K");
                    WriteTotalSumCell2(T_TOTAL, "L");
                    WriteTotalSumCell2(T_NET_BILL, "M");
                    WriteTotalSumCell2(T_PAID, "N");
                    WriteTotalSumCell2(T_PLAN_REMAINING, "O");
                    WriteTotalEmptyCell2(T_NEXT_INST);
                    WriteTotalSumCell2(T_INST_AMOUNT_DUE, "Q");
                    WriteTotalEmptyCell2(T_INST_DUE_DATE);
                    WriteTotalEmptyCell2(T_INST_STATUS);

                    ws2.Row(r2).Height = 22;

                    ws2.Column(T_INV_NO).Width = 10;
                    ws2.Column(T_INV_DATE).Width = 14;
                    ws2.Column(T_CUST_NAME).Width = 22;
                    ws2.Column(T_CNIC).Width = 18;
                    ws2.Column(T_CONTACT).Width = 14;
                    ws2.Column(T_MODEL).Width = 16;
                    ws2.Column(T_BRAND).Width = 12;
                    ws2.Column(T_MOTOR).Width = 16;
                    ws2.Column(T_CHASSIS).Width = 16;
                    ws2.Column(T_PRICE).Width = 13;
                    ws2.Column(T_QTY).Width = 6;
                    ws2.Column(T_TOTAL).Width = 14;
                    ws2.Column(T_NET_BILL).Width = 14;
                    ws2.Column(T_PAID).Width = 14;
                    ws2.Column(T_PLAN_REMAINING).Width = 16;
                    ws2.Column(T_NEXT_INST).Width = 14;
                    ws2.Column(T_INST_AMOUNT_DUE).Width = 16;
                    ws2.Column(T_INST_DUE_DATE).Width = 16;
                    ws2.Column(T_INST_STATUS).Width = 14;

                    ws2.SheetView.FreezeRows(headerRow2);
                }

                wb.SaveAs(dialog.FileName);
                MessageBox.Show("Excel file downloaded successfully.", "Success",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Download failed: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void WriteSimpleSheet(IXLWorksheet target, string label, List<CustomerInvoice> invoices)
        {
                var headerBg = XLColor.FromHtml("#2B579A");
                var headerFg = XLColor.White;
                var titleBg = XLColor.FromHtml("#1E3A6E");
                var titleFg = XLColor.White;
                var subtitleBg = XLColor.FromHtml("#D6E4F0");
                var altRowBg = XLColor.FromHtml("#F2F7FB");
                var totalBg = XLColor.FromHtml("#E8F0FE");
                var totalFg = XLColor.FromHtml("#1A237E");
                var borderColor = XLColor.FromHtml("#B0BEC5");

                string fromText = dpFrom.SelectedDate.HasValue
                    ? dpFrom.SelectedDate.Value.ToString("dd-MMM-yyyy") : "Start";
                string toText = dpTo.SelectedDate.HasValue
                    ? dpTo.SelectedDate.Value.ToString("dd-MMM-yyyy") : "End";

                // ── Local function: writes one sheet using the same layout/styling
                // that this page always used, just parameterized by sheet + data ──
                void WriteSheet(ClosedXML.Excel.IXLWorksheet ws, string subtitleLabel, List<CustomerInvoice> data)
                {
                    int totalCols = 12;
                    int row = 1;

                    var titleRange = ws.Range(row, 1, row, totalCols);
                    titleRange.Merge();
                    titleRange.Value = "Swabi Enterprises";
                    titleRange.Style
                        .Font.SetBold(true).Font.SetFontSize(16).Font.SetFontColor(titleFg)
                        .Fill.SetBackgroundColor(titleBg)
                        .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
                        .Alignment.SetVertical(XLAlignmentVerticalValues.Center);
                    ws.Row(row).Height = 28;
                    row++;

                    var subRange = ws.Range(row, 1, row, totalCols);
                    subRange.Merge();
                    subRange.Value = $"{subtitleLabel}  |  {fromText}  →  {toText}";
                    subRange.Style
                        .Font.SetFontSize(11).Font.SetFontColor(XLColor.FromHtml("#1E3A6E"))
                        .Fill.SetBackgroundColor(subtitleBg)
                        .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
                        .Alignment.SetVertical(XLAlignmentVerticalValues.Center);
                    ws.Row(row).Height = 22;
                    row++;

                    var genRange = ws.Range(row, 1, row, totalCols);
                    genRange.Merge();
                    genRange.Value = $"Generated on: {DateTime.Now:dd-MMM-yyyy  HH:mm}";
                    genRange.Style
                        .Font.SetFontSize(9).Font.SetItalic(true).Font.SetFontColor(XLColor.Gray)
                        .Fill.SetBackgroundColor(XLColor.FromHtml("#FAFAFA"))
                        .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
                    ws.Row(row).Height = 16;
                    row++;
                    row++; // blank spacer

                    int headerRow = row;
                    string[] headers =
                    {
                        "Invoice #", "Invoice Date", "Customer Name", "CNIC",
                        "Contact", "Bike Model", "Brand", "Motor No",
                        "Chassis No", "Price (₨)", "Qty", "Total (₨)"
                    };

                    for (int i = 0; i < headers.Length; i++)
                    {
                        var cell = ws.Cell(row, i + 1);
                        cell.Value = headers[i];
                        cell.Style
                            .Font.SetBold(true).Font.SetFontSize(10).Font.SetFontColor(headerFg)
                            .Fill.SetBackgroundColor(headerBg)
                            .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Center)
                            .Alignment.SetVertical(XLAlignmentVerticalValues.Center)
                            .Border.SetOutsideBorder(XLBorderStyleValues.Thin)
                            .Border.SetOutsideBorderColor(borderColor);
                    }
                    ws.Row(row).Height = 20;
                    row++;

                    int dataStartRow = row;
                    bool alternate = false;

                    foreach (var invoice in data)
                    {
                        foreach (var item in invoice.Items
                            .Where(i => !string.IsNullOrWhiteSpace(i.MotorNumber)))
                        {
                            var rowBg = alternate ? altRowBg : XLColor.White;

                            object[] values =
                            {
                                invoice.CustomerInvoiceId,
                                invoice.InvoiceDate.ToString("dd-MMM-yyyy"),
                                invoice.Customer?.Name    ?? "-",
                                invoice.Customer?.CNIC    ?? "-",
                                invoice.Customer?.Contact ?? "-",
                                item.Model,
                                item.Brand,
                                item.MotorNumber,
                                item.ChassisNumber,
                                item.Price,
                                item.Quantity,
                                item.TotalPrice
                            };

                            for (int col = 1; col <= values.Length; col++)
                            {
                                var cell = ws.Cell(row, col);
                                cell.Value = values[col - 1] is decimal d
                                    ? XLCellValue.FromObject(d)
                                    : XLCellValue.FromObject(values[col - 1]);

                                cell.Style
                                    .Fill.SetBackgroundColor(rowBg)
                                    .Font.SetFontSize(10)
                                    .Border.SetOutsideBorder(XLBorderStyleValues.Thin)
                                    .Border.SetOutsideBorderColor(borderColor);

                                if (col == 10 || col == 11 || col == 12)
                                    cell.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right);
                                else
                                    cell.Style.Alignment.SetHorizontal(XLAlignmentHorizontalValues.Left);

                                if (col == 10 || col == 12)
                                    cell.Style.NumberFormat.Format = "#,##0";
                            }

                            ws.Row(row).Height = 18;
                            alternate = !alternate;
                            row++;
                        }
                    }

                    int dataEndRow = row - 1;

                    var totalLabelRange = ws.Range(row, 1, row, 9);
                    totalLabelRange.Merge();
                    totalLabelRange.Value = "GRAND TOTAL";
                    totalLabelRange.Style
                        .Font.SetBold(true).Font.SetFontSize(11).Font.SetFontColor(totalFg)
                        .Fill.SetBackgroundColor(totalBg)
                        .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right)
                        .Border.SetOutsideBorder(XLBorderStyleValues.Medium)
                        .Border.SetOutsideBorderColor(XLColor.FromHtml("#2B579A"));

                    var qtyCell = ws.Cell(row, 11);
                    qtyCell.FormulaA1 = $"=SUM(K{dataStartRow}:K{dataEndRow})";
                    qtyCell.Style
                        .Font.SetBold(true).Font.SetFontSize(11).Font.SetFontColor(totalFg)
                        .Fill.SetBackgroundColor(totalBg)
                        .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right)
                        .Border.SetOutsideBorder(XLBorderStyleValues.Medium)
                        .Border.SetOutsideBorderColor(XLColor.FromHtml("#2B579A"));

                    var totalCell = ws.Cell(row, 12);
                    totalCell.FormulaA1 = $"=SUM(L{dataStartRow}:L{dataEndRow})";
                    totalCell.Style
                        .Font.SetBold(true).Font.SetFontSize(11).Font.SetFontColor(totalFg)
                        .Fill.SetBackgroundColor(totalBg)
                        .Alignment.SetHorizontal(XLAlignmentHorizontalValues.Right)
                        .NumberFormat.Format = "#,##0";
                    totalCell.Style
                        .Border.SetOutsideBorder(XLBorderStyleValues.Medium)
                        .Border.SetOutsideBorderColor(XLColor.FromHtml("#2B579A"));

                    ws.Row(row).Height = 22;

                    ws.Column(1).Width = 10;
                    ws.Column(2).Width = 15;
                    ws.Column(3).Width = 22;
                    ws.Column(4).Width = 18;
                    ws.Column(5).Width = 14;
                    ws.Column(6).Width = 16;
                    ws.Column(7).Width = 12;
                    ws.Column(8).Width = 16;
                    ws.Column(9).Width = 16;
                    ws.Column(10).Width = 13;
                    ws.Column(11).Width = 6;
                    ws.Column(12).Width = 14;

                    ws.SheetView.FreezeRows(headerRow);
                }

                WriteSheet(target, label, invoices);
        }
    }
}
