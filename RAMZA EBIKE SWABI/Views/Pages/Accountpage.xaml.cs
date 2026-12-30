using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ramza_EBike_Swabi.Models;
using Ramza_EBike_Swabi.Services;

namespace Ramza_EBike_Swabi.Views.Pages
{
    public class TransactionDisplayRow
    {
        public int Id { get; set; }
        public DateTime TransactionDate { get; set; }
        public string TypeDisplay { get; set; } = string.Empty;
        public string ByWhom { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public decimal CashBalanceAfter { get; set; }
        public decimal BankBalanceAfter { get; set; }
        public string? Remarks { get; set; }

        // ── Per-tab direction flags ──
        public bool IsCashIncoming { get; set; }
        public bool IsAccountIncoming { get; set; }

        // ── Cash tab affected / not ──
        public bool CashAffected { get; set; }
        // ── Account tab affected / not ──
        public bool AccountAffected { get; set; }

        // ══════════════════════════════
        // CASH TAB
        // ══════════════════════════════
        public SolidColorBrush CashRowColor => IsCashIncoming
            ? new SolidColorBrush(Color.FromRgb(0xE8, 0xF5, 0xE9))
            : new SolidColorBrush(Color.FromRgb(0xFF, 0xEB, 0xEE));
        public SolidColorBrush CashAmountColor => IsCashIncoming
            ? new SolidColorBrush(Color.FromRgb(0x1B, 0x5E, 0x20))
            : new SolidColorBrush(Color.FromRgb(0xB7, 0x1C, 0x1C));
        public string CashArrow => IsCashIncoming ? "▲" : "▼";

        // ══════════════════════════════
        // ACCOUNT TAB
        // ══════════════════════════════
        public SolidColorBrush AccountRowColor => IsAccountIncoming
            ? new SolidColorBrush(Color.FromRgb(0xE8, 0xF5, 0xE9))
            : new SolidColorBrush(Color.FromRgb(0xFF, 0xEB, 0xEE));
        public SolidColorBrush AccountAmountColor => IsAccountIncoming
            ? new SolidColorBrush(Color.FromRgb(0x1B, 0x5E, 0x20))
            : new SolidColorBrush(Color.FromRgb(0xB7, 0x1C, 0x1C));
        public string AccountArrow => IsAccountIncoming ? "▲" : "▼";

        // ══════════════════════════════
        // ALL TRANSACTIONS TAB
        // ══════════════════════════════
        // Row: green agar kuch aaya (cash ya account), red agar sirf gaya
        public SolidColorBrush RowColor
        {
            get
            {
                bool anyIncoming = (CashAffected && IsCashIncoming) ||
                                   (AccountAffected && IsAccountIncoming);
                bool anyOutgoing = (CashAffected && !IsCashIncoming) ||
                                   (AccountAffected && !IsAccountIncoming);

                // Convert/Withdraw — dono affected: mixed row — white/neutral
                if (anyIncoming && anyOutgoing)
                    return new SolidColorBrush(Color.FromRgb(0xFF, 0xF9, 0xE3)); // light yellow
                if (anyIncoming)
                    return new SolidColorBrush(Color.FromRgb(0xE8, 0xF5, 0xE9)); // green
                return new SolidColorBrush(Color.FromRgb(0xFF, 0xEB, 0xEE));     // red
            }
        }

        // Cash column in All tab
        public SolidColorBrush AllCashColor => IsCashIncoming
            ? new SolidColorBrush(Color.FromRgb(0x1B, 0x5E, 0x20))
            : new SolidColorBrush(Color.FromRgb(0xB7, 0x1C, 0x1C));
        public string AllCashArrow => IsCashIncoming ? "▲" : "▼";
        // Empty string agar cash affected nahi
        public string AllCashText => CashAffected ? $"{Amount:N2}" : string.Empty;
        public string AllCashArrowText => CashAffected ? AllCashArrow : string.Empty;

        // Account column in All tab
        public SolidColorBrush AllAccountColor => IsAccountIncoming
            ? new SolidColorBrush(Color.FromRgb(0x1B, 0x5E, 0x20))
            : new SolidColorBrush(Color.FromRgb(0xB7, 0x1C, 0x1C));
        public string AllAccountArrow => IsAccountIncoming ? "▲" : "▼";
        public string AllAccountText => AccountAffected ? $"{Amount:N2}" : string.Empty;
        public string AllAccountArrowText => AccountAffected ? AllAccountArrow : string.Empty;

        // ══════════════════════════════
        // FROM
        // ══════════════════════════════
        public static TransactionDisplayRow From(AccountTransaction t)
        {
            // Cash tab direction
            bool isCashIncoming = t.Type switch
            {
                TransactionType.CashDeposit => true,   // external → cash ↑
                TransactionType.CashWithdraw => true,   // account → cash ↑
                TransactionType.ConvertCashToAccount => false,  // cash → account: cash ↓
                TransactionType.WithdrawFromCash => false,  // spent: cash ↓
                TransactionType.WithdrawFromAccount => false,
                TransactionType.DepositToAccount => false,
                _ => false
            };

            // Account tab direction
            bool isAccountIncoming = t.Type switch
            {
                TransactionType.DepositToAccount => true,   // external → account ↑
                TransactionType.ConvertCashToAccount => true,   // cash → account ↑
                TransactionType.CashWithdraw => false,  // account → cash: account ↓
                TransactionType.WithdrawFromAccount => false,  // spent: account ↓
                TransactionType.CashDeposit => false,
                TransactionType.WithdrawFromCash => false,
                _ => false
            };

            // Which balances are affected?
            bool cashAffected = t.Type is
                TransactionType.CashDeposit or
                TransactionType.CashWithdraw or
                TransactionType.ConvertCashToAccount or
                TransactionType.WithdrawFromCash;

            bool accountAffected = t.Type is
                TransactionType.DepositToAccount or
                TransactionType.CashWithdraw or
                TransactionType.ConvertCashToAccount or
                TransactionType.WithdrawFromAccount;

            return new TransactionDisplayRow
            {
                Id = t.Id,
                TransactionDate = t.TransactionDate,
                TypeDisplay = t.Type switch
                {
                    TransactionType.CashDeposit => "Cash Deposited",
                    TransactionType.DepositToAccount => "Deposited to Account",
                    TransactionType.CashWithdraw => "Withdrawn from Account to Cash",
                    TransactionType.ConvertCashToAccount => "Cash Converted to Account",
                    TransactionType.WithdrawFromCash => "Withdrawn / Spent from Cash",
                    TransactionType.WithdrawFromAccount => "Withdrawn / Spent from Account",
                    _ => t.Type.ToString()
                },
                ByWhom = t.ByWhom,
                Amount = t.Amount,
                CashBalanceAfter = t.CashBalanceAfter,
                BankBalanceAfter = t.BankBalanceAfter,
                Remarks = t.Remarks,
                IsCashIncoming = isCashIncoming,
                IsAccountIncoming = isAccountIncoming,
                CashAffected = cashAffected,
                AccountAffected = accountAffected
            };
        }
    }

    public class ProfitDisplayRow
    {
        public int Id { get; set; }
        public string InvoiceRef { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
        public DateTime SaleDate { get; set; }
        public int BikeCount { get; set; }
        public string BikeModels { get; set; } = string.Empty;
        public decimal TotalSalePrice { get; set; }
        public decimal TotalWholesaleCost { get; set; }
        public decimal Discount { get; set; }
        public decimal Profit { get; set; }
        public string? Remarks { get; set; }

        public static ProfitDisplayRow From(ProfitRecord p) => new()
        {
            Id = p.Id,
            InvoiceRef = $"INV-{p.CustomerInvoiceId:D4}",
            CustomerName = p.CustomerName,
            SaleDate = p.SaleDate,
            BikeCount = p.BikeCount,
            BikeModels = p.BikeModels,
            TotalSalePrice = p.TotalSalePrice,
            TotalWholesaleCost = p.TotalWholesaleCost,
            Discount = p.Discount,
            Profit = p.Profit,
            Remarks = $"INV-{p.CustomerInvoiceId:D4} | {p.CustomerName}" +
                      (string.IsNullOrWhiteSpace(p.Remarks) ? "" : $" — {p.Remarks}")
        };
    }

    public class VendorCashDisplayRow
    {
        public int Id { get; set; }
        public DateTime TransactionDate { get; set; }
        public string VendorName { get; set; } = string.Empty;
        public string TypeDisplay { get; set; } = string.Empty;
        public string ByWhom { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public string Source { get; set; } = string.Empty;
        public decimal VendorCashBalanceAfter { get; set; }
        public string? Remarks { get; set; }

        public static VendorCashDisplayRow From(VendorCashLedger l) => new()
        {
            Id = l.Id,
            TransactionDate = l.TransactionDate,
            VendorName = l.VendorName,
            TypeDisplay = l.Type switch
            {
                VendorCashType.Added => "Cash Added",
                VendorCashType.Applied => "Applied to Bill Balance",
                VendorCashType.Refunded => "Refunded",
                _ => l.Type.ToString()
            },
            ByWhom = l.ByWhom,
            Amount = l.Amount,
            Source = l.Source,
            VendorCashBalanceAfter = l.VendorCashBalanceAfter,
            Remarks = l.Remarks
        };
    }

    public partial class AccountPage : Page
    {
        private readonly AccountService _accountService = new();
        private readonly ProfitService _profitService = new();
        private readonly VendorCashService _vendorCashService = new();
        private readonly MainLayout _layout;

        // ── Search / filter state ──────────────────────────────────────────────
        //
        // The date range is only in force after the user presses Filter (pressing
        // Reset releases it), which preserves the page's original behaviour of
        // opening on the recent-10 view even though the pickers are pre-filled.
        private bool _dateFilterActive = false;

        // Typing runs a real query, so it is debounced rather than fired per keystroke.
        private readonly DispatcherTimer _searchDebounce;

        // Guards against two overlapping loads racing to set ItemsSource, which would
        // otherwise let a slower earlier query overwrite a newer result.
        private int _loadToken = 0;

        public AccountPage(MainLayout layout)
        {
            InitializeComponent();
            _layout = layout;

            _searchDebounce = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            _searchDebounce.Tick += async (_, __) =>
            {
                _searchDebounce.Stop();
                await LoadDataAsync();
            };

            // A DispatcherTimer holds a reference to the page, so stop it on navigate-away
            // instead of letting a pending tick fire against a page that is already gone.
            Unloaded += (_, __) => _searchDebounce.Stop();

            dpFrom.SelectedDate = DateTime.Today.AddDays(-30);
            dpTo.SelectedDate = DateTime.Today;
            LoadAll();
        }

        private static bool IsCashTransaction(TransactionDisplayRow t) =>
            t.TypeDisplay == "Cash Deposited" ||
            t.TypeDisplay == "Withdrawn from Account to Cash" ||
            t.TypeDisplay == "Cash Converted to Account" ||
            t.TypeDisplay == "Withdrawn / Spent from Cash";

        private static bool IsAccountTransaction(TransactionDisplayRow t) =>
            t.TypeDisplay == "Deposited to Account" ||
            t.TypeDisplay == "Withdrawn / Spent from Account" ||
            t.TypeDisplay == "Withdrawn from Account to Cash" ||
            t.TypeDisplay == "Cash Converted to Account";

        // ══════════════════════════════════════════════════════════════════════
        // SEARCH BOX
        // ══════════════════════════════════════════════════════════════════════

        private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            // Restart the debounce on every keystroke; the query only runs once the
            // user pauses.
            _searchDebounce.Stop();
            _searchDebounce.Start();
        }

        private async void TxtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            _searchDebounce.Stop();          // Enter means "now", skip the wait
            await LoadDataAsync();
        }

        private async void Search_Click(object sender, RoutedEventArgs e)
        {
            _searchDebounce.Stop();
            await LoadDataAsync();
        }

        private async void ClearSearch_Click(object sender, RoutedEventArgs e)
        {
            _searchDebounce.Stop();
            txtSearch.Text = string.Empty;   // fires TextChanged, so stop the timer after
            _searchDebounce.Stop();
            await LoadDataAsync();
            txtSearch.Focus();
        }

        // ══════════════════════════════════════════════════════════════════════
        // LOAD
        //
        // Single entry point for every grid on the page. It reads the invoice number in
        // the search box and the date-filter state, then picks the right query:
        //
        //   invoice number typed → that invoice's transactions from the WHOLE ledger,
        //                          narrowed by the date range when one is active
        //   date filter active   → date-range query (previous Filter behaviour)
        //   neither              → recent rows only (previous default behaviour)
        //
        // Searching has to hit the database rather than filter the loaded list, because
        // the default view holds only the 10 most recent transactions — a client-side
        // filter would find nothing for any older invoice.
        // ══════════════════════════════════════════════════════════════════════
        private async Task LoadDataAsync()
        {
            int token = ++_loadToken;

            try
            {
                string searchText = txtSearch?.Text?.Trim() ?? string.Empty;
                int? invoiceId = AccountService.ParseInvoiceNumber(searchText);
                bool searching = invoiceId.HasValue;

                DateTime? from = _dateFilterActive ? dpFrom.SelectedDate : null;
                DateTime? to = _dateFilterActive ? dpTo.SelectedDate : null;

                // ── Balance cards: always the live figures, never filtered ──
                var balance = await _accountService.GetBalanceAsync();
                decimal vendorCash = await _vendorCashService.GetTotalVendorCashAsync();

                txtCashBalance.Text = $"PKR {balance.CashBalance:N2}";
                txtAccountBalance.Text = $"PKR {balance.BankBalance:N2}";
                txtVendorCash.Text = $"PKR {vendorCash:N2}";
                txtTotalBalance.Text = $"PKR {balance.CashBalance + balance.BankBalance + vendorCash:N2}";
                txtTotalProfit.Text = $"PKR {await _profitService.GetTotalProfitAsync():N2}";

                List<AccountTransaction> txns;
                List<ProfitRecord> profits;
                List<VendorCashLedger> ledger;

                if (searching)
                {
                    txns = await _accountService.SearchByInvoiceAsync(invoiceId!.Value, from, to);
                    profits = await _profitService.GetProfitByInvoiceAsync(invoiceId.Value);

                    // Vendor cash entries are not tied to a customer invoice, so an
                    // invoice search cannot narrow that tab. It keeps its normal view.
                    ledger = (from.HasValue && to.HasValue)
                        ? await _vendorCashService.GetLedgerByDateRangeAsync(from.Value, to.Value)
                        : await _vendorCashService.GetRecentLedgerAsync(20);
                }
                else if (from.HasValue && to.HasValue)
                {
                    txns = await _accountService.GetTransactionsByDateRangeAsync(from.Value, to.Value);
                    profits = await _profitService.GetProfitByDateRangeAsync(from.Value, to.Value);
                    ledger = await _vendorCashService.GetLedgerByDateRangeAsync(from.Value, to.Value);
                }
                else
                {
                    txns = await _accountService.GetRecentTransactionsAsync(10);
                    profits = await _profitService.GetRecentProfitRecordsAsync(10);
                    ledger = await _vendorCashService.GetRecentLedgerAsync(20);
                }

                var instalmentTxnIds = await _accountService.GetInstalmentTransactionIdsAsync();

                // A newer load started while this one was awaiting — drop these results
                // instead of overwriting the newer ones.
                if (token != _loadToken) return;

                var allRows = txns.Select(TransactionDisplayRow.From).ToList();
                var cashList = allRows.Where(IsCashTransaction).ToList();
                var accountList = allRows.Where(IsAccountTransaction).ToList();
                var instalmentList = allRows.Where(r => instalmentTxnIds.Contains(r.Id)).ToList();

                dgTransactions.ItemsSource = allRows;
                dgCashTransactions.ItemsSource = cashList;
                dgAccountTransactions.ItemsSource = accountList;
                dgInstalmentTransactions.ItemsSource = instalmentList;

                dgProfit.ItemsSource = profits.Select(ProfitDisplayRow.From).ToList();
                txtFilteredProfit.Text = $"PKR {profits.Sum(p => p.Profit):N2}";

                dgVendorCash.ItemsSource = ledger.Select(VendorCashDisplayRow.From).ToList();
                txtVendorCashTotal.Text = $"PKR {vendorCash:N2}";

                var perVendor = await _vendorCashService.GetAllVendorCashBalancesAsync();
                if (token != _loadToken) return;
                txtVendorBalanceSummary.Text = perVendor.Count > 0
                    ? string.Join("  |  ", perVendor.Select(v => $"{v.VendorName}: PKR {v.Balance:N2}"))
                    : "No vendor cash balances";

                // ── Hint line ──
                if (searching)
                {
                    string invRef = AccountService.BuildInvoiceRef(invoiceId!.Value);
                    txnCountHint.Text = allRows.Count == 0
                        ? $"{invRef}: koi transaction nahi mili."
                        : $"{invRef}: {allRows.Count} transaction(s) " +
                          $"(Cash: {cashList.Count}, Account: {accountList.Count}, " +
                          $"Instalment: {instalmentList.Count})";
                }
                else if (!string.IsNullOrWhiteSpace(searchText))
                {
                    // Text typed but no digits in it — say so rather than silently
                    // showing the unfiltered list as if the search had run.
                    txnCountHint.Text = "Invoice number likhein (jaise 42 ya INV-0042).";
                }
                else
                {
                    string scope = (from.HasValue && to.HasValue)
                        ? $"{from.Value:dd-MMM-yyyy} → {to.Value:dd-MMM-yyyy}"
                        : "Recent 10";
                    txnCountHint.Text =
                        $"{scope}: {allRows.Count} transaction(s) " +
                        $"(Cash: {cashList.Count}, Account: {accountList.Count}, " +
                        $"Instalment: {instalmentList.Count})";
                }
            }
            catch (Exception ex)
            {
                if (token != _loadToken) return;
                MessageBox.Show($"Error loading account data: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // Kept so existing callers keep working unchanged.
        private async void LoadAll() => await LoadDataAsync();

        private async void Filter_Click(object sender, RoutedEventArgs e)
        {
            if (dpFrom.SelectedDate == null || dpTo.SelectedDate == null)
            { MessageBox.Show("Please select both From and To dates."); return; }

            if (dpFrom.SelectedDate.Value > dpTo.SelectedDate.Value)
            { MessageBox.Show("From date cannot be later than To date."); return; }

            _dateFilterActive = true;
            await LoadDataAsync();
        }

        private async void Reset_Click(object sender, RoutedEventArgs e)
        {
            _searchDebounce.Stop();
            dpFrom.SelectedDate = DateTime.Today.AddDays(-30);
            dpTo.SelectedDate = DateTime.Today;
            _dateFilterActive = false;
            if (txtSearch != null) txtSearch.Text = string.Empty;
            _searchDebounce.Stop();
            await LoadDataAsync();
        }

        private async void ClearHistory_Click(object sender, RoutedEventArgs e)
        {
            var confirm = MessageBox.Show(
                "Clear ALL transaction history? Balances will NOT be affected.",
                "Confirm", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;
            await _accountService.ClearTransactionHistoryAsync();
            dgTransactions.ItemsSource = null;
            dgCashTransactions.ItemsSource = null;
            dgAccountTransactions.ItemsSource = null;
            dgInstalmentTransactions.ItemsSource = null;
            txnCountHint.Text = "Transaction history cleared.";
        }

        private async void ClearProfitHistory_Click(object sender, RoutedEventArgs e)
        {
            var confirm = MessageBox.Show(
                "Clear ALL profit history? Total profit card will reset to 0.",
                "Confirm", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;
            await _profitService.ClearProfitHistoryAsync();
            dgProfit.ItemsSource = null;
            txtFilteredProfit.Text = "PKR 0.00";
            txtTotalProfit.Text = "PKR 0.00";
        }

        private void AddConvert_Click(object sender, RoutedEventArgs e)
        {
            var win = new AccountTransactionWindow { Owner = Window.GetWindow(this) };
            if (win.ShowDialog() == true) LoadAll();
        }

        private void Back_Click(object sender, RoutedEventArgs e)
            => _layout.Navigate(new DashboardPage(_layout));
    }
}