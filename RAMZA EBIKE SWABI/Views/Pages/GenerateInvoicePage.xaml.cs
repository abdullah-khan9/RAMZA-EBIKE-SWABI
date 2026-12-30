using Microsoft.EntityFrameworkCore;
using Ramza_EBike_Swabi.Models;
using Ramza_EBike_Swabi.Services;
using Ramza_EBike_Swabi.Services.Pdf;
using Ramza_EBike_Swabi.Views.Windows;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Ramza_EBike_Swabi.Views.Pages
{
    public partial class GenerateInvoicePage : Page
    {
        private readonly BikeService _bikeService = new();
        private readonly InvoiceService _invoiceService = new();
        private readonly AccountService _accountService = new();
        private readonly InvoiceDraftService _draftService = new();
        private readonly InstalmentService _instalmentService = new();

        private InvoiceTabManagerPage? _tabManager;
        private CustomerInvoice? _editingInvoice;

        private int _draftId = 0;
        private int _tabOrder = 0;
        private bool _isDirty = false;
        public bool IsDirty => _isDirty;

        private System.Windows.Threading.DispatcherTimer? _autoSaveTimer;
        private bool _suppressMotorChanged = false;
        private bool _suppressDirty = false;
        private bool _pageLoaded = false; // Page fully loaded hone ka flag

        private TextBox? _activeMotorBox;
        private Popup? _activeMotorPopup;
        private ListBox? _activeMotorList;
        private CustomerInvoiceItem? _activeItem;

        private List<InvoiceInstalment> _pendingInstalments = new();

        // ✅ Snapshot of the instalment plan already saved in the DB for the invoice being
        // edited (read-only — never passed to SaveInstalmentsAsync directly), plus a flag
        // for whether the user explicitly rebuilt the plan this session via "Setup
        // Instalments". Without this, editing an invoice with an existing plan silently left
        // that plan unrecalculated even after NetBill/Remaining changed.
        private List<InvoiceInstalment> _existingInstalmentsSnapshot = new();
        private bool _instalmentsReplaced = false;

        // ✅ Creation-payment tracking — the invoice-edit form's Cash/Account boxes now
        // represent ONLY the amount paid when the bill was generated, never the cumulative
        // total. This prevents the edit flow from ever touching or double-counting money
        // collected separately via "Pay Due" or Instalments.
        private int? _creationHistoryId = null;
        private decimal _originalCreationPaidCash = 0m;
        private decimal _originalCreationPaidAccount = 0m;
        // Money already collected via Pay Due / Instalments — fixed for the duration of
        // this edit session, never shown in or edited through the boxes above, but always
        // included in the true RemainingBalance / NetBill math.
        private decimal _otherPaidCash = 0m;
        private decimal _otherPaidAccount = 0m;

        public ObservableCollection<CustomerInvoiceItem> BillItems { get; } = new();

        // ================== CONSTRUCTORS ==================
        public GenerateInvoicePage()
        {
            InitializeComponent();
            dgBillItems.ItemsSource = BillItems;
            BillItems.CollectionChanged += (_, __) =>
            {
                if (!_suppressDirty) ScheduleAutoSave();
                Recalculate(null, null);
            };

            _autoSaveTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1.5)
            };
            _autoSaveTimer.Tick += async (_, __) =>
            {
                _autoSaveTimer.Stop();
                await PersistDraftAsync();
            };

            AddEmptyRow();

            // Page load complete hone par flag set karo
            Loaded += (_, __) => _pageLoaded = true;
        }

        public GenerateInvoicePage(CustomerInvoice invoice) : this()
        {
            _editingInvoice = invoice;
            _ = OpenInvoiceForEditAsync(invoice);
        }

        public void SetTabManager(InvoiceTabManagerPage tabManager)
            => _tabManager = tabManager;

        public void SetDraftId(int draftId) => _draftId = draftId;

        // ================== DRAFT ==================
        private void ScheduleAutoSave()
        {
            _isDirty = true;
            _autoSaveTimer?.Stop();
            _autoSaveTimer?.Start();
        }

        private async Task PersistDraftAsync()
        {
            if (_draftId <= 0) return;
            try
            {
                await _draftService.SaveDraftAsync(
                    _draftId, GetCurrentTabTitle(), CaptureDraftData(), _tabOrder);
            }
            catch { }
        }

        private InvoiceDraftData CaptureDraftData() => new()
        {
            Name = txtName?.Text ?? string.Empty,
            FatherName = txtFName?.Text ?? string.Empty,
            Contact = txtContact?.Text ?? string.Empty,
            CNIC = txtCNIC?.Text ?? string.Empty,
            Address = txtAddress?.Text ?? string.Empty,
            Discount = txtDiscount?.Text ?? string.Empty,
            Paid = txtPaidCash?.Text ?? string.Empty,
            AccountDetail = txtAccountDetail?.Text ?? string.Empty,
            Remarks = txtRemarks?.Text ?? string.Empty,
            IsCash = true,
            WarrantyCardGiven = chkWarrantyCard?.IsChecked == true,
            VoucherGivenToCustomer = chkVoucherCustomer?.IsChecked == true,
            VoucherIssuedByCompany = chkVoucherCompany?.IsChecked == true,
            DueDate = dpDueDate?.SelectedDate,
            Items = BillItems
                .Where(i => !string.IsNullOrWhiteSpace(i.MotorNumber))
                .Select(i => new DraftBikeItem
                {
                    BikeId = i.BikeId,
                    Model = i.Model,
                    Brand = i.Brand,
                    MotorPower = i.MotorPower,
                    Color = i.Color,
                    MotorNumber = i.MotorNumber,
                    ChassisNumber = i.ChassisNumber,
                    Warranty = i.Warranty,
                    Price = i.Price,
                    Quantity = i.Quantity
                }).ToList()
        };

        public void RestoreFromDraft(InvoiceDraftData data)
        {
            _suppressDirty = true;

            txtName.Text = data.Name;
            txtFName.Text = data.FatherName;
            txtContact.Text = data.Contact;
            txtCNIC.Text = data.CNIC;
            txtAddress.Text = data.Address;
            txtDiscount.Text = data.Discount;
            if (txtPaidCash != null) txtPaidCash.Text = data.Paid;
            if (txtPaidAccount != null) txtPaidAccount.Text = string.Empty;
            if (txtRemarks != null) txtRemarks.Text = data.Remarks;
            if (txtAccountDetail != null) txtAccountDetail.Text = data.AccountDetail;
            if (chkWarrantyCard != null) chkWarrantyCard.IsChecked = data.WarrantyCardGiven;
            if (chkVoucherCustomer != null) chkVoucherCustomer.IsChecked = data.VoucherGivenToCustomer;
            if (chkVoucherCompany != null) chkVoucherCompany.IsChecked = data.VoucherIssuedByCompany;
            if (dpDueDate != null) dpDueDate.SelectedDate = data.DueDate;

            BillItems.Clear();
            foreach (var item in data.Items)
                BillItems.Add(new CustomerInvoiceItem
                {
                    BikeId = item.BikeId,
                    Model = item.Model,
                    Brand = item.Brand,
                    MotorPower = item.MotorPower,
                    Color = item.Color,
                    MotorNumber = item.MotorNumber,
                    ChassisNumber = item.ChassisNumber,
                    Warranty = item.Warranty,
                    Price = item.Price,
                    Quantity = item.Quantity
                });

            AddEmptyRow();
            Recalculate(null, null);
            _suppressDirty = false;
            _isDirty = false;
        }

        public async Task ClearDraftAsync()
        {
            if (_draftId > 0)
                await _draftService.DeleteDraftAsync(_draftId);
        }

        private string GetCurrentTabTitle()
        {
            string name = txtName?.Text?.Trim() ?? string.Empty;
            return string.IsNullOrWhiteSpace(name) ? "New Invoice" : name;
        }

        // ================== EMPTY ROW ==================
        private void AddEmptyRow()
        {
            BillItems.Add(new CustomerInvoiceItem
            {
                BikeId = null,
                Quantity = 1,
                Model = string.Empty,
                Brand = string.Empty,
                MotorPower = string.Empty,
                Color = string.Empty,
                MotorNumber = string.Empty,
                ChassisNumber = string.Empty,
                Warranty = string.Empty
            });
        }

        private void MarkDirty(object sender, TextChangedEventArgs e)
        {
            if (!_suppressDirty) ScheduleAutoSave();
        }

        private void DpDueDate_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_suppressDirty) ScheduleAutoSave();
        }

        // ================== LOAD FOR EDIT ==================
        private void LoadInvoiceForEdit(CustomerInvoice invoice)
        {
            _suppressDirty = true;

            txtName.Text = invoice.Customer?.Name ?? string.Empty;
            txtFName.Text = invoice.Customer?.FatherName ?? string.Empty;
            txtContact.Text = invoice.Customer?.Contact ?? string.Empty;
            txtCNIC.Text = invoice.Customer?.CNIC ?? string.Empty;
            txtAddress.Text = invoice.Customer?.Address ?? string.Empty;
            txtDiscount.Text = invoice.Discount.ToString("N2");

            bool isLegacyBill = invoice.AmountPaidCash == 0 &&
                                 invoice.AmountPaidAccount == 0 &&
                                 invoice.AmountPaid > 0;

            if (txtPaidCash != null)
                txtPaidCash.Text = isLegacyBill
                    ? invoice.AmountPaid.ToString("N2")
                    : invoice.AmountPaidCash.ToString("N2");

            if (txtPaidAccount != null)
                txtPaidAccount.Text = isLegacyBill
                    ? "0"
                    : invoice.AmountPaidAccount.ToString("N2");

            if (txtRemarks != null) txtRemarks.Text = invoice.Remarks ?? string.Empty;
            if (dpDueDate != null) dpDueDate.SelectedDate = invoice.DueDate;

            if (chkWarrantyCard != null) chkWarrantyCard.IsChecked = invoice.WarrantyCardGiven;
            if (chkVoucherCustomer != null) chkVoucherCustomer.IsChecked = invoice.VoucherGivenToCustomer;
            if (chkVoucherCompany != null) chkVoucherCompany.IsChecked = invoice.VoucherIssuedByCompany;

            BillItems.Clear();
            if (invoice.Items != null)
                foreach (var item in invoice.Items)
                    BillItems.Add(item);

            AddEmptyRow();
            Recalculate(null, null);
            _suppressDirty = false;
            _isDirty = false;
        }

        public async Task OpenInvoiceForEditAsync(CustomerInvoice invoice)
        {
            try
            {
                using var db = new Data.AppDbContext();
                var freshInvoice = await db.CustomerInvoices
                    .Include(i => i.Customer)
                    .Include(i => i.Items)
                    .FirstOrDefaultAsync(i => i.CustomerInvoiceId == invoice.CustomerInvoiceId);

                if (freshInvoice == null)
                {
                    MessageBox.Show("Invoice not found in database.", "Error",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                _editingInvoice = freshInvoice;
                LoadInvoiceForEdit(freshInvoice);

                // ✅ Load existing instalment plan (if any) purely as a read-only snapshot —
                // used to detect staleness at save time. It is NOT reused for re-insertion;
                // that only happens if the user explicitly redoes it via "Setup Instalments".
                _existingInstalmentsSnapshot = await _instalmentService.GetInstalmentsAsync(freshInvoice.CustomerInvoiceId);
                _instalmentsReplaced = false;
                _pendingInstalments = new List<InvoiceInstalment>();

                _suppressDirty = true;
                if (_existingInstalmentsSnapshot.Any())
                {
                    decimal planTotal = _existingInstalmentsSnapshot.Sum(i => i.Amount);
                    if (chkInstalments != null) chkInstalments.IsChecked = true;
                    if (pnlInstalmentSummary != null) pnlInstalmentSummary.Visibility = Visibility.Visible;
                    if (btnSetupInstalments != null) btnSetupInstalments.Visibility = Visibility.Visible;
                    if (txtInstalmentSummary != null)
                        txtInstalmentSummary.Text =
                            $"✅ Existing plan: {_existingInstalmentsSnapshot.Count} instalments  |  Total: PKR {planTotal:N2}  " +
                            "(tabdeeli ke liye 'Setup Instalments' dobara kholein)";
                }
                else
                {
                    if (chkInstalments != null) chkInstalments.IsChecked = false;
                }
                _suppressDirty = false;

                // ✅ Creation-payment tracking — find the row (if any) marking what was
                // paid when this invoice was originally generated. Everything else already
                // collected (Due/Instalment payments) is "other paid" — fixed, never shown
                // in or edited through these boxes.
                var history = await db.CustomerPaymentHistories
                    .Where(h => h.CustomerInvoiceId == freshInvoice.CustomerInvoiceId)
                    .ToListAsync();

                var creationRow = history.FirstOrDefault(h => h.IsCreationPayment);
                _creationHistoryId = creationRow?.Id;

                // Everything collected AFTER the bill was generated (Pay Due / Instalments).
                var laterRows = history.Where(h => !h.IsCreationPayment).ToList();
                _otherPaidCash = laterRows.Sum(h => h.AmountPaidCash);
                _otherPaidAccount = laterRows.Sum(h => h.AmountPaidAccount);

                // Older history rows stored only AmountPaid without the Cash/Account
                // breakdown. Fold that unsplit remainder into cash so the totals below
                // still add up to the invoice's real AmountPaid.
                decimal laterUnsplit = laterRows.Sum(h =>
                    h.AmountPaid - h.AmountPaidCash - h.AmountPaidAccount);
                if (laterUnsplit > 0) _otherPaidCash += laterUnsplit;

                // Invoice-level totals, with the same legacy fallback: a bill saved
                // before the split columns existed has AmountPaid set but both
                // AmountPaidCash and AmountPaidAccount at zero.
                decimal invPaidCash = freshInvoice.AmountPaidCash;
                decimal invPaidAccount = freshInvoice.AmountPaidAccount;
                if (invPaidCash == 0 && invPaidAccount == 0 && freshInvoice.AmountPaid > 0)
                    invPaidCash = freshInvoice.AmountPaid;

                // Never let the later-payments figure exceed what the invoice says was
                // paid, otherwise the two halves stop summing to AmountPaid and the
                // remaining balance drifts.
                _otherPaidCash = Math.Min(_otherPaidCash, invPaidCash);
                _otherPaidAccount = Math.Min(_otherPaidAccount, invPaidAccount);

                // ✅ The creation portion is DERIVED (invoice total minus everything
                // collected later) rather than read off the creation history row.
                // Invoices generated before IsCreationPayment existed have no such row
                // at all, and reading it gave 0 — which made the Paid boxes show 0 while
                // the full amount silently sat in "other paid". Any edit then added the
                // re-typed amount ON TOP of that, double-counting the payment and
                // posting a fresh full-amount transaction to the Account page.
                _originalCreationPaidCash = Math.Max(0, invPaidCash - _otherPaidCash);
                _originalCreationPaidAccount = Math.Max(0, invPaidAccount - _otherPaidAccount);

                _suppressDirty = true;
                if (txtPaidCash != null) txtPaidCash.Text = _originalCreationPaidCash.ToString("N2");
                if (txtPaidAccount != null) txtPaidAccount.Text = _originalCreationPaidAccount.ToString("N2");

                decimal otherTotal = _otherPaidCash + _otherPaidAccount;
                if (pnlOtherPaidHint != null && txtOtherPaidHint != null)
                {
                    if (otherTotal > 0)
                    {
                        txtOtherPaidHint.Text =
                            $"ℹ️ PKR {otherTotal:N2} already collected separately via Pay Due / Instalments " +
                            $"(Cash: {_otherPaidCash:N2}, Account: {_otherPaidAccount:N2}) — not shown/editable here. " +
                            "Edit those via the Payment History window instead.";
                        pnlOtherPaidHint.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        pnlOtherPaidHint.Visibility = Visibility.Collapsed;
                    }
                }
                Recalculate(null, null);
                _suppressDirty = false;

                _isDirty = false;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to load invoice for editing:\n\n{ex.Message}",
                    "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ================== MOTOR AUTOCOMPLETE ==================
        private async void MotorBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressMotorChanged) return;
            if (sender is not TextBox tb) return;
            if (tb.Parent is not Grid grid) return;

            var popup = grid.Children.OfType<Popup>().FirstOrDefault();
            var listBox = popup?.Child is Border b ? b.Child as ListBox : null;
            if (popup == null || listBox == null) return;

            _activeMotorBox = tb;
            _activeMotorPopup = popup;
            _activeMotorList = listBox;
            _activeItem = tb.DataContext as CustomerInvoiceItem;

            string typed = tb.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(typed)) { popup.IsOpen = false; return; }

            var bikes = await _bikeService.GetAllBikesAsync();
            var suggestions = bikes
                .Where(bk => !string.IsNullOrWhiteSpace(bk.MotorNumber) &&
                              bk.MotorNumber.ToLower().Contains(typed.ToLower()))
                .Take(8).ToList();

            if (suggestions.Count == 0) { popup.IsOpen = false; return; }

            listBox.ItemsSource = suggestions;
            listBox.DisplayMemberPath = "MotorNumber";
            popup.IsOpen = true;
        }

        private void MotorSuggestionList_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not ListBox lb) return;
            Bike? selected = lb.SelectedItem as Bike;
            if (selected == null && lb.InputHitTest(e.GetPosition(lb)) is FrameworkElement fe)
                selected = fe.DataContext as Bike;
            if (selected == null) return;
            ApplyBikeToRow(selected);
            if (_activeMotorPopup != null) _activeMotorPopup.IsOpen = false;
        }

        private void ApplyBikeToRow(Bike bike)
        {
            if (_activeItem == null || _activeMotorBox == null) return;
            _suppressMotorChanged = true;

            _activeItem.BikeId = bike.BikeId;
            _activeItem.MotorNumber = bike.MotorNumber;
            _activeItem.ChassisNumber = bike.ChassisNumber;
            _activeItem.Model = bike.Model;
            _activeItem.Brand = bike.Brand;
            _activeItem.MotorPower = bike.MotorPower;
            _activeItem.Color = bike.Color;
            _activeItem.Warranty = bike.Warranty;
            _activeItem.Price = bike.Price;
            _activeItem.Quantity = 1;

            _activeMotorBox.Text = bike.MotorNumber;
            _suppressMotorChanged = false;

            Dispatcher.InvokeAsync(() =>
            {
                dgBillItems.CommitEdit(DataGridEditingUnit.Row, true);
                dgBillItems.Items.Refresh();
                var lastRow = BillItems.LastOrDefault();
                if (lastRow != null && !string.IsNullOrWhiteSpace(lastRow.MotorNumber))
                    AddEmptyRow();
                Recalculate(null, null);
                ScheduleAutoSave();
            }, System.Windows.Threading.DispatcherPriority.Background);
        }

        private void DgBillItems_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            Dispatcher.InvokeAsync(() =>
            {
                var lastRow = BillItems.LastOrDefault();
                if (lastRow != null && !string.IsNullOrWhiteSpace(lastRow.MotorNumber))
                    AddEmptyRow();
                Recalculate(null, null);
                ScheduleAutoSave();
            }, System.Windows.Threading.DispatcherPriority.Background);
        }

        private void RemoveBike_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is CustomerInvoiceItem item)
            {
                BillItems.Remove(item);
                if (BillItems.Count == 0) AddEmptyRow();
                Recalculate(null, null);
                ScheduleAutoSave();
            }
        }

        // ================== CALCULATIONS ==================
        private void Recalculate(object? sender, TextChangedEventArgs? e)
        {
            try
            {
                decimal total = BillItems
                    .Where(i => !string.IsNullOrWhiteSpace(i.MotorNumber))
                    .Sum(i => i.TotalPrice);
                decimal discount = decimal.TryParse(txtDiscount?.Text, out var d) ? d : 0;
                decimal paidCash = decimal.TryParse(txtPaidCash?.Text, out var pc) ? pc : 0;
                decimal paidAccount = decimal.TryParse(txtPaidAccount?.Text, out var pa) ? pa : 0;
                decimal net = total - discount;
                // ✅ True remaining balance = NetBill minus EVERYTHING ever paid — the
                // creation-portion (editable, in these boxes) PLUS whatever was already
                // collected separately via Pay Due / Instalments (fixed, not shown here).
                decimal remaining = net - paidCash - paidAccount - _otherPaidCash - _otherPaidAccount;

                if (txtTotal != null) txtTotal.Text = total.ToString("N2");
                if (txtNetBill != null) txtNetBill.Text = net.ToString("N2");
                if (txtCashPaidDisplay != null) txtCashPaidDisplay.Text = paidCash.ToString("N2");
                if (txtAccountPaidDisplay != null) txtAccountPaidDisplay.Text = paidAccount.ToString("N2");
                if (txtRemaining != null) txtRemaining.Text = remaining.ToString("N2");
            }
            catch { }
        }

        // ================== PRINT ==================
        private void BtnPrintInvoice_Click(object sender, RoutedEventArgs e)
        {
            var validItems = BillItems
                .Where(i => !string.IsNullOrWhiteSpace(i.MotorNumber)).ToList();

            if (validItems.Count == 0 ||
                string.IsNullOrWhiteSpace(txtName?.Text) ||
                string.IsNullOrWhiteSpace(txtContact?.Text))
            {
                MessageBox.Show("Please complete customer details and add at least one bike.");
                return;
            }

            try
            {
                Recalculate(null, null);
                InvoicePdfService.Generate(BuildInvoiceObject(validItems));
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Print failed: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ================== SAVE ==================
        private async void BtnSaveInvoice_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(txtName?.Text))
                {
                    MessageBox.Show("Customer Name is required.", "Validation",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (string.IsNullOrWhiteSpace(txtContact?.Text))
                {
                    MessageBox.Show("Customer Contact is required.", "Validation",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var validItems = BillItems
                    .Where(i => !string.IsNullOrWhiteSpace(i.MotorNumber)).ToList();

                if (validItems.Count == 0)
                {
                    MessageBox.Show("Please add at least one bike.", "Validation",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                Recalculate(null, null);

                // ✅ These now represent ONLY the invoice-creation portion — the boxes no
                // longer show the cumulative total (see OpenInvoiceForEditAsync).
                decimal.TryParse(txtPaidCash?.Text, out decimal newCreationPaidCash);
                decimal.TryParse(txtPaidAccount?.Text, out decimal newCreationPaidAccount);

                if (newCreationPaidCash < 0 || newCreationPaidAccount < 0)
                {
                    MessageBox.Show("Paid amount minus (negative) nahi ho sakta.", "Validation",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // ✅ Total paid can never exceed the net bill. The creation portion is
                // editable here, the Pay Due / Instalment portion is fixed, so the check
                // has to be against the sum of both — otherwise reducing the discount or
                // removing a bike could leave the invoice paid more than it is worth and
                // push RemainingBalance negative.
                decimal netCheck = decimal.TryParse(
                    txtNetBill?.Text?.Replace(",", "").Replace("PKR", "").Trim(),
                    out var parsedNet) ? parsedNet : 0m;
                decimal totalPaidAfterEdit = newCreationPaidCash + newCreationPaidAccount
                                           + _otherPaidCash + _otherPaidAccount;

                if (totalPaidAfterEdit - netCheck > 0.01m)
                {
                    decimal alreadyCollected = _otherPaidCash + _otherPaidAccount;
                    MessageBox.Show(
                        $"Total paid (PKR {totalPaidAfterEdit:N2}) net bill (PKR {netCheck:N2}) se zyada hai.\n\n" +
                        $"Bill ke waqt di gayi raqam : PKR {newCreationPaidCash + newCreationPaidAccount:N2}\n" +
                        $"Pay Due / Instalments se   : PKR {alreadyCollected:N2}\n\n" +
                        (alreadyCollected > 0
                            ? "Pay Due / Instalment ki payments yahan se edit nahi hoti — un ke liye Payment History window use karein."
                            : "Braye meherbani paid amount ya discount theek karein."),
                        "Overpayment", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                bool isEdit = _editingInvoice != null;

                var invoice = BuildInvoiceObject(validItems, newCreationPaidCash, newCreationPaidAccount);
                bool success;
                int? newCreationCashTxnId = null;
                int? newCreationAcctTxnId = null;

                if (!isEdit)
                {
                    success = await _invoiceService.AddInvoiceAsync(invoice, validItems);

                    if (success && (newCreationPaidCash > 0 || newCreationPaidAccount > 0))
                    {
                        string invoiceRef = $"INV-{invoice.CustomerInvoiceId:D4}";
                        string customerName = txtName.Text.Trim();

                        if (newCreationPaidCash > 0)
                            newCreationCashTxnId = await _accountService.RecordInvoicePaymentAsync(
                                newCreationPaidCash, customerName, invoiceRef, isCash: true);

                        if (newCreationPaidAccount > 0)
                            newCreationAcctTxnId = await _accountService.RecordInvoicePaymentAsync(
                                newCreationPaidAccount, customerName, invoiceRef, isCash: false);

                        // ✅ Record this as the invoice's own creation-payment history entry
                        // — dated at bill generation, distinct from later Due/Instalment
                        // payments — so it shows up properly in Payment History.
                        using var creationDb = new Data.AppDbContext();
                        creationDb.CustomerPaymentHistories.Add(new CustomerPaymentHistory
                        {
                            CustomerInvoiceId = invoice.CustomerInvoiceId,
                            AmountPaid = newCreationPaidCash + newCreationPaidAccount,
                            AmountPaidCash = newCreationPaidCash,
                            AmountPaidAccount = newCreationPaidAccount,
                            PaymentDate = invoice.InvoiceDate,
                            ReceivedBy = customerName,
                            PaymentMethod = "Invoice Creation",
                            RemainingAfter = invoice.RemainingBalance,
                            CashTransactionId = newCreationCashTxnId,
                            AccountTransactionId = newCreationAcctTxnId,
                            IsCreationPayment = true
                        });
                        await creationDb.SaveChangesAsync();
                    }
                }
                else
                {
                    invoice.CustomerInvoiceId = _editingInvoice!.CustomerInvoiceId;
                    success = await _invoiceService.UpdateInvoiceAsync(invoice);

                    if (success)
                    {
                        string invoiceRef = $"INV-{invoice.CustomerInvoiceId:D4}";
                        string customerName = txtName.Text.Trim();

                        using var editDb = new Data.AppDbContext();

                        var creationRow = _creationHistoryId.HasValue
                            ? await editDb.CustomerPaymentHistories.FindAsync(_creationHistoryId.Value)
                            : null;

                        // ✅ Apply the account-balance change based ONLY on the creation-
                        // portion diff — Due/Instalment money is completely untouched here.
                        newCreationCashTxnId = await _accountService.ApplyInvoicePaymentEditAsync(
                            editDb, creationRow?.CashTransactionId,
                            _originalCreationPaidCash, newCreationPaidCash,
                            customerName, invoiceRef, isCash: true, "[Invoice Edit]");

                        newCreationAcctTxnId = await _accountService.ApplyInvoicePaymentEditAsync(
                            editDb, creationRow?.AccountTransactionId,
                            _originalCreationPaidAccount, newCreationPaidAccount,
                            customerName, invoiceRef, isCash: false, "[Invoice Edit]");

                        decimal newCreationTotal = newCreationPaidCash + newCreationPaidAccount;

                        // NOTE: newCreation*TxnId comes back null when the edit was posted
                        // as a delta-only adjustment row (a payment that had no linked
                        // ledger row to begin with, e.g. an invoice created before the
                        // link existed). That null is CORRECT and must be stored: the
                        // adjustment row holds only the difference, so linking it here
                        // would make the next edit overwrite that difference with a full
                        // amount and inflate the Account page. Storing null also clears a
                        // stale link when the original row was deleted by hand.
                        if (creationRow != null)
                        {
                            if (newCreationTotal <= 0)
                            {
                                editDb.CustomerPaymentHistories.Remove(creationRow);
                            }
                            else
                            {
                                creationRow.AmountPaid = newCreationTotal;
                                creationRow.AmountPaidCash = newCreationPaidCash;
                                creationRow.AmountPaidAccount = newCreationPaidAccount;
                                creationRow.CashTransactionId = newCreationCashTxnId;
                                creationRow.AccountTransactionId = newCreationAcctTxnId;
                            }
                        }
                        else if (newCreationTotal > 0)
                        {
                            editDb.CustomerPaymentHistories.Add(new CustomerPaymentHistory
                            {
                                CustomerInvoiceId = invoice.CustomerInvoiceId,
                                AmountPaid = newCreationTotal,
                                AmountPaidCash = newCreationPaidCash,
                                AmountPaidAccount = newCreationPaidAccount,
                                PaymentDate = _editingInvoice!.InvoiceDate,
                                ReceivedBy = customerName,
                                PaymentMethod = "Invoice Creation",
                                RemainingAfter = invoice.RemainingBalance,
                                CashTransactionId = newCreationCashTxnId,
                                AccountTransactionId = newCreationAcctTxnId,
                                IsCreationPayment = true
                            });
                        }

                        await editDb.SaveChangesAsync();

                        // ✅ Keep every history row's RemainingAfter consistent after this
                        // change — same logic Payment History itself uses.
                        await PaymentHistoryWindow.RecalculateRemainingAfterAsync(editDb, invoice.CustomerInvoiceId);
                        await editDb.SaveChangesAsync();
                    }
                }

                // ── Instalments save — invoice save hone ke BAAD ──
                // ✅ Only persist a NEW plan when the user explicitly rebuilt it this session
                // (via "Setup Instalments" — those are fresh entities, safe to insert).
                // An existing plan loaded from the DB is never blindly re-saved as-is;
                // instead we check whether it still matches the (possibly changed)
                // remaining balance and warn if it doesn't, so a stale plan is never silent.
                if (success && chkInstalments?.IsChecked == true)
                {
                    if (_instalmentsReplaced && _pendingInstalments.Any())
                    {
                        await _instalmentService.SaveInstalmentsAsync(
                            invoice.CustomerInvoiceId, _pendingInstalments);
                    }
                    else if (isEdit && _existingInstalmentsSnapshot.Any())
                    {
                        decimal planTotal = _existingInstalmentsSnapshot.Sum(i => i.Amount);
                        decimal newRemaining = invoice.RemainingBalance;
                        if (Math.Abs(planTotal - newRemaining) >= 1)
                        {
                            MessageBox.Show(
                                $"Invoice save ho gayi hai, lekin is ke maujooda instalment plan ka total " +
                                $"(PKR {planTotal:N2}) naye remaining balance (PKR {newRemaining:N2}) se match nahi karta.\n\n" +
                                "Braye meherbani 'Setup Instalments' se plan dobara balance karein.",
                                "Instalment Plan Out of Sync", MessageBoxButton.OK, MessageBoxImage.Warning);
                        }
                    }
                }

                if (success)
                {
                    MessageBox.Show("Invoice saved successfully!", "Saved",
                        MessageBoxButton.OK, MessageBoxImage.Information);

                    await ClearDraftAsync();
                    _tabManager?.RenameActiveTab($"Saved: {txtName.Text.Trim()}");
                    _isDirty = false;
                    ResetFormPublic();

                    if (_tabManager != null)
                    {
                        string newTitle = $"New Invoice {DateTime.Now:HH:mm}";
                        _draftId = await _draftService.CreateDraftAsync(newTitle, _tabOrder);
                    }
                }
                else
                {
                    MessageBox.Show("Failed to save invoice.", "Error",
                        MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                string inner = ex.InnerException?.InnerException?.Message
                            ?? ex.InnerException?.Message
                            ?? "No detail";
                MessageBox.Show(
                    $"Error saving invoice:\n\n{ex.Message}\n\nDetail:\n{inner}",
                    "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ================== BUILD INVOICE ==================
        private CustomerInvoice BuildInvoiceObject(
            List<CustomerInvoiceItem> validItems,
            decimal? explicitPaidCash = null,
            decimal? explicitPaidAccount = null)
        {
            decimal.TryParse(txtDiscount?.Text, out var discount);

            decimal creationPaidCash = explicitPaidCash
                ?? (decimal.TryParse(txtPaidCash?.Text, out var pc) ? pc : 0m);
            decimal creationPaidAccount = explicitPaidAccount
                ?? (decimal.TryParse(txtPaidAccount?.Text, out var pa) ? pa : 0m);

            // ✅ Always fold in money already collected separately (Pay Due / Instalments) —
            // this form only ever represents/edits the invoice-creation portion, but the
            // invoice's stored AmountPaid/RemainingBalance must always reflect the true total.
            decimal paidCash = creationPaidCash + _otherPaidCash;
            decimal paidAccount = creationPaidAccount + _otherPaidAccount;
            decimal paid = paidCash + paidAccount;

            decimal.TryParse(
                txtNetBill?.Text?.Replace(",", "").Replace("PKR", "").Trim() ?? "0",
                out decimal net);

            // Clamped: the save handler already blocks overpayment, so this only guards
            // against a sub-rupee rounding residue being persisted as a negative balance.
            decimal remaining = Math.Max(0, net - paid);

            string paymentMethod = (paidCash > 0 && paidAccount > 0) ? "Cash + Account"
                                 : paidAccount > 0 ? "Account"
                                 : "Cash";

            string? accountDetail = txtAccountDetail?.Text?.Trim();
            string remarks = txtRemarks?.Text?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(accountDetail))
                remarks = string.IsNullOrWhiteSpace(remarks)
                    ? $"Account: {accountDetail}"
                    : $"{remarks} | Account: {accountDetail}";

            return new CustomerInvoice
            {
                Customer = new Customer
                {
                    Name = txtName?.Text?.Trim() ?? string.Empty,
                    FatherName = txtFName?.Text?.Trim() ?? string.Empty,
                    Contact = txtContact?.Text?.Trim() ?? string.Empty,
                    CNIC = txtCNIC?.Text?.Trim() ?? string.Empty,
                    Address = txtAddress?.Text?.Trim() ?? string.Empty
                },
                InvoiceDate = DateTime.Now,
                DueDate = dpDueDate?.SelectedDate,
                Items = validItems,
                TotalAmount = validItems.Sum(i => i.TotalPrice),
                Discount = discount,
                NetBill = net,
                AmountPaid = paid,
                AmountPaidCash = paidCash,
                AmountPaidAccount = paidAccount,
                RemainingBalance = remaining,
                Status = remaining <= 0 ? "Clear"
                                       : paid == 0 ? "Unpaid"
                                       : "Partially Paid",
                PaymentMethod = paymentMethod,
                Remarks = remarks,
                WarrantyCardGiven = chkWarrantyCard?.IsChecked == true,
                VoucherGivenToCustomer = chkVoucherCustomer?.IsChecked == true,
                VoucherIssuedByCompany = chkVoucherCompany?.IsChecked == true
            };
        }

        public void ResetFormPublic() => ResetForm();

        private void ResetForm()
        {
            _suppressDirty = true;

            BillItems.Clear();
            AddEmptyRow();

            txtName?.Clear(); txtFName?.Clear();
            txtContact?.Clear(); txtCNIC?.Clear();
            txtAddress?.Clear(); txtDiscount?.Clear();
            txtPaidCash?.Clear(); txtPaidAccount?.Clear();
            txtRemarks?.Clear(); txtAccountDetail?.Clear();

            if (dpDueDate != null) dpDueDate.SelectedDate = null;
            if (chkWarrantyCard != null) chkWarrantyCard.IsChecked = false;
            if (chkVoucherCustomer != null) chkVoucherCustomer.IsChecked = false;
            if (chkVoucherCompany != null) chkVoucherCompany.IsChecked = false;

            // Instalment reset
            _pendingInstalments.Clear();
            _existingInstalmentsSnapshot.Clear();
            _instalmentsReplaced = false;
            if (chkInstalments != null) chkInstalments.IsChecked = false;
            if (pnlInstalmentSummary != null) pnlInstalmentSummary.Visibility = Visibility.Collapsed;
            if (btnSetupInstalments != null) btnSetupInstalments.Visibility = Visibility.Collapsed;
            if (txtInstalmentSummary != null) txtInstalmentSummary.Text = "No instalment plan set.";

            // ✅ Creation-payment tracking reset
            _creationHistoryId = null;
            _originalCreationPaidCash = 0m;
            _originalCreationPaidAccount = 0m;
            _otherPaidCash = 0m;
            _otherPaidAccount = 0m;
            if (pnlOtherPaidHint != null) pnlOtherPaidHint.Visibility = Visibility.Collapsed;

            _editingInvoice = null;
            _isDirty = false;
            _suppressDirty = false;
            Recalculate(null, null);
        }

        // ================== INSTALMENTS ==================
        private void ChkInstalments_Changed(object sender, RoutedEventArgs e)
        {
            // Page fully load hone se pehle return karo — crash se bachao
            if (!_pageLoaded) return;
            if (pnlInstalmentSummary == null || btnSetupInstalments == null) return;

            bool enabled = chkInstalments?.IsChecked == true;

            pnlInstalmentSummary.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            btnSetupInstalments.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;

            if (!enabled)
            {
                _pendingInstalments.Clear();
                if (txtInstalmentSummary != null)
                    txtInstalmentSummary.Text = "No instalment plan set.";
            }

            if (!_suppressDirty) ScheduleAutoSave();
        }

        private void EditInstalmentPlan_Click(object sender, RoutedEventArgs e)
        {
            decimal.TryParse(
                txtRemaining?.Text?.Replace(",", "").Replace("PKR", "").Trim(),
                out decimal remaining);

            if (remaining <= 0)
            {
                MessageBox.Show(
                    "Pehle invoice ka remaining balance set karo (Net Bill - Payment).",
                    "No Remaining Amount", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string customerName = txtName?.Text?.Trim() ?? "Customer";

            var win = new InstalmentWindow(
                remaining,
                customerName,
                _editingInvoice?.CustomerInvoiceId ?? 0)
            {
                Owner = Window.GetWindow(this)
            };

            if (win.ShowDialog() == true)
            {
                _pendingInstalments = win.Result;
                _instalmentsReplaced = true;
                UpdateInstalmentSummary();
                if (!_suppressDirty) ScheduleAutoSave();
            }
        }

        private void UpdateInstalmentSummary()
        {
            if (txtInstalmentSummary == null) return;

            if (!_pendingInstalments.Any())
            {
                txtInstalmentSummary.Text = "No instalment plan set.";
                return;
            }

            int count = _pendingInstalments.Count;
            decimal total = _pendingInstalments.Sum(i => i.Amount);
            string first = _pendingInstalments.Min(i => i.DueDate).ToString("dd-MMM-yyyy");
            string last = _pendingInstalments.Max(i => i.DueDate).ToString("dd-MMM-yyyy");

            txtInstalmentSummary.Text =
                $"✅ {count} instalments  |  Total: PKR {total:N2}  |  {first} → {last}";
        }
    }
}