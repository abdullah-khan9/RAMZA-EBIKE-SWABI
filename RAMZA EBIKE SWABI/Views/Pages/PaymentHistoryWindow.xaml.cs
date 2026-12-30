// PaymentHistoryWindow.xaml.cs
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.EntityFrameworkCore;
using Ramza_EBike_Swabi.Data;
using Ramza_EBike_Swabi.Models;
using Ramza_EBike_Swabi.Services;

namespace Ramza_EBike_Swabi.Views.Pages
{
    public partial class PaymentHistoryWindow : Window
    {
        private readonly CustomerInvoice _invoice;
        private readonly InstalmentService _instalmentService = new();

        // ✅ Issue 3: Callback so CustomerDuesPage can reload after changes
        public bool WasModified { get; private set; } = false;

        public PaymentHistoryWindow(CustomerInvoice invoice)
        {
            InitializeComponent();
            _invoice = invoice;
            _ = LoadAsync();
        }

        // ── Load ──────────────────────────────────────────────────────────────
        private async System.Threading.Tasks.Task LoadAsync()
        {
            // Always fetch fresh invoice from DB
            using var db = new AppDbContext();
            var freshInv = await db.CustomerInvoices
                .Include(i => i.Customer)
                .FirstOrDefaultAsync(i => i.CustomerInvoiceId == _invoice.CustomerInvoiceId);

            if (freshInv == null) return;

            string name = freshInv.Customer?.Name ?? "Customer";
            lblTitle.Text = $"Payment History — {name}";
            lblSubtitle.Text =
                $"Invoice #INV-{freshInv.CustomerInvoiceId:D4}   " +
                $"Net Bill: ₨ {freshInv.NetBill:N0}   " +
                $"Total Paid: ₨ {freshInv.AmountPaid:N0}   " +
                $"Remaining: ₨ {freshInv.RemainingBalance:N0}";

            var rows = await db.CustomerPaymentHistories
                .Where(h => h.CustomerInvoiceId == _invoice.CustomerInvoiceId)
                .OrderBy(h => h.PaymentDate)
                .ThenBy(h => h.Id)
                .ToListAsync();

            dgHistory.ItemsSource = rows
                .Select((r, i) => new PaymentHistoryRow
                {
                    RowNumber = i + 1,
                    Id = r.Id,
                    PaymentDate = r.PaymentDate,
                    AmountPaid = r.AmountPaid,
                    AmountPaidCash = r.AmountPaidCash,
                    AmountPaidAccount = r.AmountPaidAccount,
                    RemainingAfter = r.RemainingAfter,
                    PaymentMethod = r.PaymentMethod,
                    ReceivedBy = r.ReceivedBy,
                    CashTransactionId = r.CashTransactionId,
                    AccountTransactionId = r.AccountTransactionId,
                    InstalmentId = r.InstalmentId,
                    IsCreationPayment = r.IsCreationPayment
                }).ToList();
        }

        // ══════════════════════════════════════════════════════════════════════
        // EDIT
        // ══════════════════════════════════════════════════════════════════════
        private async void EditPayment_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not PaymentHistoryRow row) return;

            InvoiceInstalment? linkedInstalment = null;
            if (row.InstalmentId.HasValue)
            {
                using var lookupDb = new AppDbContext();
                linkedInstalment = await lookupDb.InvoiceInstalments.FindAsync(row.InstalmentId.Value);
            }

            var win = new EditPaymentWindow(row, linkedInstalment) { Owner = this };
            if (win.ShowDialog() != true) return;

            try
            {
                using var db = new AppDbContext();

                var history = await db.CustomerPaymentHistories.FindAsync(row.Id);
                if (history == null) return;

                var inv = await db.CustomerInvoices
                    .Include(i => i.Customer)
                    .FirstOrDefaultAsync(i => i.CustomerInvoiceId == history.CustomerInvoiceId);
                if (inv == null) return;

                // Declared as a non-nullable local so the balance can be captured by
                // the ledger helper below without tripping nullable-reference warnings
                // (flow analysis does not carry the null check into a local function).
                var balanceRow = await db.AccountBalances.FirstOrDefaultAsync();
                if (balanceRow == null) return;
                AccountBalance balance = balanceRow;

                decimal oldCash = history.AmountPaidCash;
                decimal oldAccount = history.AmountPaidAccount;
                decimal oldTotal = history.AmountPaid;

                // Older rows stored only AmountPaid with no Cash/Account split. Without
                // folding that remainder into cash, oldCash reads 0 while the money is
                // already in the balance, and the delta below would re-post the whole
                // amount instead of the difference.
                decimal oldUnsplit = oldTotal - oldCash - oldAccount;
                if (oldUnsplit > 0) oldCash += oldUnsplit;

                decimal newCash = win.NewCashAmount;
                decimal newAccount = win.NewAccountAmount;
                decimal newTotal = newCash + newAccount;
                decimal diff = newTotal - oldTotal;

                // ✅ Overpayment guard: the edited total (across all payment history for this
                // invoice) must not push AmountPaid past NetBill. A small tolerance keeps
                // decimal rounding from blocking an otherwise exact full settlement.
                decimal projectedAmountPaid = inv.AmountPaid + diff;
                if (projectedAmountPaid - inv.NetBill > 0.01m)
                {
                    MessageBox.Show(
                        $"Yeh tabdeeli AmountPaid (₨ {projectedAmountPaid:N0}) ko NetBill (₨ {inv.NetBill:N0}) se zyada kar degi.\n\nBraye meherbani amount check karein.",
                        "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                // ── Update invoice totals ──
                inv.AmountPaid = Math.Max(0, inv.AmountPaid + diff);
                inv.AmountPaidCash = Math.Max(0, inv.AmountPaidCash + (newCash - oldCash));
                inv.AmountPaidAccount = Math.Max(0, inv.AmountPaidAccount + (newAccount - oldAccount));

                // ✅ Derived rather than decremented, so NetBill = AmountPaid + Remaining
                // stays true even if the stored remaining had already drifted.
                inv.RemainingBalance = Math.Max(0, inv.NetBill - inv.AmountPaid);
                inv.Status = inv.RemainingBalance <= 0 ? "Clear"
                           : inv.AmountPaid == 0 ? "Unpaid"
                                                       : "Partially Paid";

                string invoiceRef = $"INV-{inv.CustomerInvoiceId:D4}";
                string customerName = inv.Customer?.Name ?? history.ReceivedBy;

                string methodLabel = history.InstalmentId.HasValue ? "Instalment payment"
                                   : history.IsCreationPayment ? "Invoice payment"
                                                               : "Due payment";

                // ══════════════════════════════════════════════════════════════════
                // LEDGER ADJUSTMENT — DELTA ONLY, AND ALWAYS VISIBLE
                //
                // Two rules, both required:
                //
                //   1. The balance only ever moves by (newAmt - oldAmt), so editing a
                //      payment can never re-post money that was already banked.
                //
                //   2. A posted ledger row is never silently rewritten. Every change gets
                //      its OWN row, dated today, so it appears at the top of the Account
                //      page. Editing the original row in place kept its original date, so
                //      the row stayed buried down the list — the balance moved but nothing
                //      showed up and there was no way to tell what had happened.
                //
                //      old == 0, new > 0 → a normal payment row for the full amount (this
                //                          IS the payment), linked to the payment record.
                //      old > 0, changed  → ONE adjustment row for Math.Abs(delta): deposit
                //                          when the payment went up, withdrawal when it
                //                          went down. The original row keeps its amount and
                //                          date so the ledger still sums correctly, and
                //                          only gets a short "revised" note appended.
                //      new == 0          → ONE reversal row for the full old amount; the
                //                          original stays, so original + reversal = 0.
                //
                // Returns the transaction id that should stay linked to this payment.
                // ══════════════════════════════════════════════════════════════════
                async System.Threading.Tasks.Task<int?> ApplyLedgerDeltaAsync(
                    bool isCash, decimal oldAmt, decimal newAmt, int? linkedTxnId)
                {
                    if (oldAmt < 0) oldAmt = 0;
                    if (newAmt < 0) newAmt = 0;

                    decimal delta = newAmt - oldAmt;

                    AccountTransaction? originalTxn = linkedTxnId.HasValue
                        ? await db.AccountTransactions.FindAsync(linkedTxnId.Value)
                        : null;

                    // Nothing changed. Returning originalTxn?.Id also clears a stale link
                    // when the original row was removed by hand.
                    if (delta == 0) return originalTxn?.Id;

                    // The only place the balance moves: by the delta, once.
                    if (isCash) balance.CashBalance += delta;
                    else balance.BankBalance += delta;

                    string source = isCash ? "Cash" : "Account";

                    // ── Brand new payment leg: this row IS the payment, so link it. ──
                    if (oldAmt <= 0)
                    {
                        var paymentTxn = new AccountTransaction
                        {
                            Type = isCash ? TransactionType.CashDeposit
                                          : TransactionType.DepositToAccount,
                            ByWhom = win.NewReceivedBy,
                            Amount = newAmt,
                            TransactionDate = win.NewDate,
                            Remarks = $"{invoiceRef} | {customerName} | {methodLabel} ({source}) [ADDED IN EDIT]",
                            CashBalanceAfter = balance.CashBalance,
                            BankBalanceAfter = balance.BankBalance
                        };
                        db.AccountTransactions.Add(paymentTxn);
                        await db.SaveChangesAsync();
                        return paymentTxn.Id;
                    }

                    // ── Revising or removing an existing leg: post a contra entry. ──
                    bool removed = newAmt <= 0;
                    bool increased = delta > 0;

                    string action = removed ? "PAYMENT REMOVED"
                                  : increased ? "PAYMENT INCREASED"
                                              : "PAYMENT REDUCED";

                    db.AccountTransactions.Add(new AccountTransaction
                    {
                        Type = increased
                            ? (isCash ? TransactionType.CashDeposit : TransactionType.DepositToAccount)
                            : (isCash ? TransactionType.WithdrawFromCash : TransactionType.WithdrawFromAccount),
                        ByWhom = win.NewReceivedBy,
                        Amount = Math.Abs(delta),
                        TransactionDate = DateTime.Now,   // today, so it surfaces
                        Remarks = $"{invoiceRef} | {customerName} | {methodLabel} {action} ({source}) | " +
                                  $"Was: PKR {oldAmt:N0} → Now: PKR {newAmt:N0} | " +
                                  $"{(increased ? "Added" : "Deducted")}: PKR {Math.Abs(delta):N0}",
                        CashBalanceAfter = balance.CashBalance,
                        BankBalanceAfter = balance.BankBalance
                    });

                    // Leave the original row's amount and date alone so the ledger still
                    // adds up; note on it that it was revised.
                    if (originalTxn != null)
                        originalTxn.Remarks = AppendRevisionNote(originalTxn.Remarks, oldAmt, newAmt);

                    return removed ? null : linkedTxnId;
                }

                history.CashTransactionId = await ApplyLedgerDeltaAsync(
                    isCash: true, oldCash, newCash, history.CashTransactionId);

                history.AccountTransactionId = await ApplyLedgerDeltaAsync(
                    isCash: false, oldAccount, newAccount, history.AccountTransactionId);

                // ── Update history record ──
                history.AmountPaid = newTotal;
                history.AmountPaidCash = newCash;
                history.AmountPaidAccount = newAccount;
                history.PaymentDate = win.NewDate;
                history.ReceivedBy = win.NewReceivedBy;

                // ✅ Instalment-linked payments keep their "Instalment #N (...)" label instead
                // of being overwritten with the generic Cash/Account text, and the linked
                // instalment's own PaidAmount/PaidCash/PaidAccount/Status get updated to match.
                if (history.InstalmentId.HasValue)
                {
                    string source = (newCash > 0 && newAccount > 0) ? "Cash + Account"
                                   : newAccount > 0 ? "Account" : "Cash";
                    await _instalmentService.AdjustInstalmentPaidAmountAsync(
                        db, history.InstalmentId.Value, newCash - oldCash, newAccount - oldAccount);

                    var instForLabel = await db.InvoiceInstalments.FindAsync(history.InstalmentId.Value);
                    history.PaymentMethod = instForLabel != null
                        ? $"Instalment #{instForLabel.InstalmentNumber} ({source})"
                        : history.PaymentMethod;
                }
                else if (history.IsCreationPayment)
                {
                    history.PaymentMethod = "Invoice Creation";
                }
                else
                {
                    history.PaymentMethod = (newCash > 0 && newAccount > 0) ? "Cash + Account"
                                              : newAccount > 0 ? "Bank Transfer" : "Cash";
                }

                await db.SaveChangesAsync();

                // ✅ Issue 1: Recalculate RemainingAfter properly
                await RecalculateRemainingAfterAsync(db, inv.CustomerInvoiceId);
                await db.SaveChangesAsync();

                WasModified = true; // ✅ Issue 3: flag for CustomerDuesPage

                MessageBox.Show("Payment updated successfully!", "Updated",
                    MessageBoxButton.OK, MessageBoxImage.Information);

                await LoadAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error updating payment:\n{ex.Message}",
                    "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ══════════════════════════════════════════════════════════════════════
        // DELETE
        // ══════════════════════════════════════════════════════════════════════
        private async void DeletePayment_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as Button)?.DataContext is not PaymentHistoryRow row) return;

            var confirm = MessageBox.Show(
                $"Delete this payment of ₨ {row.AmountPaid:N0}?\n\n" +
                $"Cash: ₨ {row.AmountPaidCash:N0}   Account: ₨ {row.AmountPaidAccount:N0}\n\n" +
                (row.InstalmentId.HasValue
                    ? "Account transactions will be reversed, the linked instalment's status will be re-calculated, and invoice balance will be updated."
                    : row.IsCreationPayment
                        ? "This is the amount paid when the invoice was generated. Account transactions will be reversed and invoice balance will be updated."
                        : "Account transactions will be reversed and invoice balance will be updated."),
                "Confirm Delete",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            try
            {
                using var db = new AppDbContext();

                var history = await db.CustomerPaymentHistories.FindAsync(row.Id);
                if (history == null) return;

                var inv = await db.CustomerInvoices
                    .FirstOrDefaultAsync(i => i.CustomerInvoiceId == history.CustomerInvoiceId);
                if (inv == null) return;

                // Declared as a non-nullable local so the balance can be captured by
                // the ledger helper below without tripping nullable-reference warnings
                // (flow analysis does not carry the null check into a local function).
                var balanceRow = await db.AccountBalances.FirstOrDefaultAsync();
                if (balanceRow == null) return;
                AccountBalance balance = balanceRow;

                string delInvoiceRef = $"INV-{inv.CustomerInvoiceId:D4}";
                string delMethodLabel = history.InstalmentId.HasValue ? "Instalment payment"
                                      : history.IsCreationPayment ? "Invoice payment"
                                                                  : "Due payment";

                // Older rows stored only AmountPaid with no Cash/Account split. Treat that
                // unsplit remainder as cash so the reversal below covers the full amount
                // instead of silently reversing nothing.
                decimal delCash = history.AmountPaidCash;
                decimal delAccount = history.AmountPaidAccount;
                decimal delUnsplit = history.AmountPaid - delCash - delAccount;
                if (delUnsplit > 0) delCash += delUnsplit;

                // ══════════════════════════════════════════════════════════════════
                // REVERSE THE LEDGER — ALWAYS VISIBLE
                //
                // The original transaction row is NOT deleted. A reversal row is posted
                // against it instead, dated today, so original + reversal = 0 and the
                // deletion is plainly visible at the top of the Account page.
                //
                // Deleting the original row is what hid this before: the balance dropped
                // but every trace of the payment vanished from the transaction list, so
                // there was no way to see that anything had been removed, or by how much.
                //
                // The balance is reversed whether or not a linked row still exists. That
                // reversal used to sit inside the `CashTransactionId.HasValue` check, so
                // deleting a payment with no linked row (old records, or a row removed by
                // hand) reduced the invoice but left the money in the balance for good.
                // ══════════════════════════════════════════════════════════════════
                async System.Threading.Tasks.Task ReverseLedgerAsync(
                    bool isCash, decimal amount, int? linkedTxnId)
                {
                    if (amount <= 0) return;

                    if (isCash) balance.CashBalance -= amount;
                    else balance.BankBalance -= amount;

                    string source = isCash ? "Cash" : "Account";

                    db.AccountTransactions.Add(new AccountTransaction
                    {
                        Type = isCash ? TransactionType.WithdrawFromCash
                                      : TransactionType.WithdrawFromAccount,
                        ByWhom = history.ReceivedBy,
                        Amount = amount,
                        TransactionDate = DateTime.Now,
                        Remarks = $"{delInvoiceRef} | {delMethodLabel} DELETED ({source}) | " +
                                  $"Reversed PKR {amount:N0} | " +
                                  $"Original payment date: {history.PaymentDate:dd-MMM-yyyy}",
                        CashBalanceAfter = balance.CashBalance,
                        BankBalanceAfter = balance.BankBalance
                    });

                    // Mark the original row rather than removing it, so the pair reads as
                    // "payment, then reversal" instead of the payment silently disappearing.
                    if (linkedTxnId.HasValue)
                    {
                        var originalTxn = await db.AccountTransactions.FindAsync(linkedTxnId.Value);
                        if (originalTxn != null)
                            originalTxn.Remarks = AppendDeletionNote(originalTxn.Remarks);
                    }
                }

                await ReverseLedgerAsync(isCash: true, delCash, history.CashTransactionId);
                await ReverseLedgerAsync(isCash: false, delAccount, history.AccountTransactionId);

                // ── Update invoice ──
                inv.AmountPaid = Math.Max(0, inv.AmountPaid - history.AmountPaid);
                inv.AmountPaidCash = Math.Max(0, inv.AmountPaidCash - delCash);
                inv.AmountPaidAccount = Math.Max(0, inv.AmountPaidAccount - delAccount);

                // ✅ Derive the remaining balance from NetBill instead of adding the
                // deleted amount back onto the stored value. Incrementing could push
                // RemainingBalance above NetBill whenever the stored figures had already
                // drifted; deriving it keeps NetBill = AmountPaid + RemainingBalance true
                // after every delete.
                inv.RemainingBalance = Math.Max(0, inv.NetBill - inv.AmountPaid);
                inv.Status = inv.RemainingBalance <= 0 ? "Clear"
                           : inv.AmountPaid == 0 ? "Unpaid"
                                                       : "Partially Paid";

                // ✅ Reverse the linked instalment too — otherwise it stays marked
                // Paid/Partially Paid even though its payment was just deleted.
                if (history.InstalmentId.HasValue)
                {
                    await _instalmentService.AdjustInstalmentPaidAmountAsync(
                        db, history.InstalmentId.Value, -delCash, -delAccount);
                }

                // ── Delete history record ──
                db.CustomerPaymentHistories.Remove(history);
                await db.SaveChangesAsync();

                // ✅ Issue 1: Recalculate RemainingAfter
                await RecalculateRemainingAfterAsync(db, inv.CustomerInvoiceId);
                await db.SaveChangesAsync();

                WasModified = true; // ✅ Issue 3

                MessageBox.Show("Payment deleted and balances reversed successfully!",
                    "Deleted", MessageBoxButton.OK, MessageBoxImage.Information);

                await LoadAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Error deleting payment:\n{ex.Message}",
                    "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ══════════════════════════════════════════════════════════════════════
        // NOTE HELPERS
        //
        // These only ever touch a transaction's Remarks text. The Amount and
        // TransactionDate of a posted row are never changed, so the ledger keeps summing
        // to the correct total and the original payment date stays truthful. A single
        // marker is used and replaced on repeat, so repeated edits do not grow the text
        // without limit.
        // ══════════════════════════════════════════════════════════════════════
        private static string AppendRevisionNote(string? remarks, decimal oldAmount, decimal newAmount)
        {
            const string marker = " | ⟲ Revised";
            string baseText = TrimAtMarker(remarks, marker);

            return baseText +
                   $"{marker}: PKR {oldAmount:N0} → PKR {newAmount:N0} " +
                   $"on {DateTime.Now:dd-MMM-yyyy} (see adjustment entry)";
        }

        private static string AppendDeletionNote(string? remarks)
        {
            const string marker = " | ✖ Payment deleted";
            string baseText = TrimAtMarker(remarks, marker);

            return baseText + $"{marker} on {DateTime.Now:dd-MMM-yyyy} (see reversal entry)";
        }

        private static string TrimAtMarker(string? remarks, string marker)
        {
            string text = remarks ?? string.Empty;
            int at = text.IndexOf(marker, StringComparison.Ordinal);
            return at >= 0 ? text.Substring(0, at) : text;
        }

        // ══════════════════════════════════════════════════════════════════════
        // ✅ Issue 1: Fixed RemainingAfter calculation
        // Starting point = netBill - amount paid at invoice creation (not in history)
        // ✅ Now public so GenerateInvoicePage can reuse the same logic after editing
        // the invoice's own creation-payment history row.
        // ══════════════════════════════════════════════════════════════════════
        public static async System.Threading.Tasks.Task RecalculateRemainingAfterAsync(
            AppDbContext db, int invoiceId)
        {
            var inv = await db.CustomerInvoices
                .FirstOrDefaultAsync(i => i.CustomerInvoiceId == invoiceId);
            if (inv == null) return;

            var entries = await db.CustomerPaymentHistories
                .Where(h => h.CustomerInvoiceId == invoiceId)
                .OrderBy(h => h.PaymentDate)
                .ThenBy(h => h.Id)
                .ToListAsync();

            // Amount paid at invoice creation = total AmountPaid - sum of all history payments
            decimal historyTotal = entries.Sum(h => h.AmountPaid);
            decimal paidAtCreation = Math.Max(0, inv.AmountPaid - historyTotal);
            decimal running = inv.NetBill - paidAtCreation;

            foreach (var entry in entries)
            {
                running -= entry.AmountPaid;
                entry.RemainingAfter = Math.Max(0, running);
            }
        }
    }

    // ── ViewModel ─────────────────────────────────────────────────────────────
    public class PaymentHistoryRow
    {
        public int RowNumber { get; set; }
        public int Id { get; set; }
        public DateTime PaymentDate { get; set; }
        public decimal AmountPaid { get; set; }
        public decimal AmountPaidCash { get; set; }
        public decimal AmountPaidAccount { get; set; }
        public decimal RemainingAfter { get; set; }
        public string PaymentMethod { get; set; } = string.Empty;
        public string ReceivedBy { get; set; } = string.Empty;
        public int? CashTransactionId { get; set; }
        public int? AccountTransactionId { get; set; }
        public int? InstalmentId { get; set; }
        public bool IsCreationPayment { get; set; }
    }
}