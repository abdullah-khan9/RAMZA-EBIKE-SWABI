// Services/AccountService.cs
using Microsoft.EntityFrameworkCore;
using Ramza_EBike_Swabi.Data;
using Ramza_EBike_Swabi.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Ramza_EBike_Swabi.Services
{
    public class AccountService
    {
        // ===========================
        // GET BALANCE
        // ===========================
        public async Task<AccountBalance> GetBalanceAsync()
        {
            using var db = new AppDbContext();
            var balance = await db.AccountBalances.FirstOrDefaultAsync();
            if (balance == null)
            {
                balance = new AccountBalance { CashBalance = 0, BankBalance = 0 };
                db.AccountBalances.Add(balance);
                await db.SaveChangesAsync();
            }
            return balance;
        }

        // ===========================
        // PROCESS MANUAL TRANSACTION
        // ===========================
        public async Task<(bool Success, string Message)> ProcessTransactionAsync(
            TransactionType type,
            decimal amount,
            string byWhom,
            DateTime transactionDate,
            string? remarks)
        {
            if (amount <= 0)
                return (false, "Amount must be greater than zero.");

            if (string.IsNullOrWhiteSpace(byWhom))
                return (false, "Please enter who performed this transaction.");

            using var db = new AppDbContext();

            var balance = await db.AccountBalances.FirstOrDefaultAsync();
            if (balance == null)
            {
                balance = new AccountBalance { CashBalance = 0, BankBalance = 0 };
                db.AccountBalances.Add(balance);
                await db.SaveChangesAsync();
            }

            switch (type)
            {
                case TransactionType.CashDeposit:
                    // External cash → Cash Balance badh jata hai
                    balance.CashBalance += amount;
                    break;

                case TransactionType.DepositToAccount:
                    // External transfer → Bank Balance badh jata hai
                    balance.BankBalance += amount;
                    break;

                case TransactionType.ConvertCashToAccount:
                    // Cash → Account: Cash kam, Account zyada
                    if (balance.CashBalance < amount)
                        return (false, $"Insufficient cash balance. Available: PKR {balance.CashBalance:N2}");
                    balance.CashBalance -= amount;
                    balance.BankBalance += amount;
                    break;

                case TransactionType.CashWithdraw:
                    // Account → Cash: Bank kam, Cash zyada
                    if (balance.BankBalance < amount)
                        return (false, $"Insufficient account balance. Available: PKR {balance.BankBalance:N2}");
                    balance.BankBalance -= amount;
                    balance.CashBalance += amount;
                    break;

                case TransactionType.WithdrawFromCash:
                    // Spend from Cash: sirf Cash kam hota hai
                    if (balance.CashBalance < amount)
                        return (false, $"Insufficient cash balance. Available: PKR {balance.CashBalance:N2}");
                    balance.CashBalance -= amount;
                    break;

                case TransactionType.WithdrawFromAccount:
                    // ✅ NEW — Spend from Account: sirf Bank Balance kam hota hai
                    if (balance.BankBalance < amount)
                        return (false, $"Insufficient account balance. Available: PKR {balance.BankBalance:N2}");
                    balance.BankBalance -= amount;
                    break;
            }

            db.AccountTransactions.Add(new AccountTransaction
            {
                Type = type,
                ByWhom = byWhom.Trim(),
                Amount = amount,
                TransactionDate = transactionDate,
                Remarks = remarks?.Trim(),
                CashBalanceAfter = balance.CashBalance,
                BankBalanceAfter = balance.BankBalance
            });

            await db.SaveChangesAsync();
            return (true, "Transaction recorded successfully.");
        }

        // ===========================
        // INVOICE PAYMENT — NEW INVOICE
        // ===========================
        public async Task<int?> RecordInvoicePaymentAsync(
            decimal amount,
            string customerName,
            string invoiceRef,
            bool isCash)
        {
            if (amount <= 0) return null;

            using var db = new AppDbContext();

            var balance = await db.AccountBalances.FirstOrDefaultAsync();
            if (balance == null)
            {
                balance = new AccountBalance { CashBalance = 0, BankBalance = 0 };
                db.AccountBalances.Add(balance);
                await db.SaveChangesAsync();
            }

            if (isCash)
                balance.CashBalance += amount;
            else
                balance.BankBalance += amount;

            var txn = new AccountTransaction
            {
                Type = isCash
                    ? TransactionType.CashDeposit
                    : TransactionType.DepositToAccount,
                ByWhom = customerName,
                Amount = amount,
                TransactionDate = DateTime.Now,
                Remarks = $"{invoiceRef} | {customerName} | Invoice payment ({(isCash ? "Cash" : "Account")})",
                CashBalanceAfter = balance.CashBalance,
                BankBalanceAfter = balance.BankBalance
            };
            db.AccountTransactions.Add(txn);

            await db.SaveChangesAsync();
            return txn.Id;
        }

        // ═══════════════════════════════════════════════════════════════════════
        // DEPRECATED — DO NOT USE FOR NEW CODE. Currently called from nowhere.
        //
        // This always appends a brand new "correction" row and never touches the
        // original transaction, so an edited payment ends up spread across two or
        // more ledger rows with no link back to the payment it belongs to. Use
        // ApplyInvoicePaymentEditAsync instead: it moves the balance by the delta
        // only and edits the original row in place where one exists.
        //
        // Kept solely so no existing caller can break; delete once verified unused.
        // ═══════════════════════════════════════════════════════════════════════
        [Obsolete("Use ApplyInvoicePaymentEditAsync — this method double-posts edited payments as separate correction rows.")]
        public async Task RecordInvoicePaymentEditAsync(
            decimal oldPaid,
            decimal newPaid,
            string customerName,
            string invoiceRef,
            bool isCash)
        {
            decimal diff = newPaid - oldPaid;
            if (diff == 0) return;

            using var db = new AppDbContext();

            var balance = await db.AccountBalances.FirstOrDefaultAsync();
            if (balance == null)
            {
                balance = new AccountBalance { CashBalance = 0, BankBalance = 0 };
                db.AccountBalances.Add(balance);
                await db.SaveChangesAsync();
            }

            if (diff > 0)
            {
                if (isCash) balance.CashBalance += diff;
                else balance.BankBalance += diff;
            }
            else
            {
                decimal absDiff = Math.Abs(diff);
                if (isCash)
                {
                    balance.CashBalance -= absDiff;
                    if (balance.CashBalance < 0) balance.CashBalance = 0;
                }
                else
                {
                    balance.BankBalance -= absDiff;
                    if (balance.BankBalance < 0) balance.BankBalance = 0;
                }
            }

            string direction = diff > 0 ? "Additional payment" : "Payment correction";

            db.AccountTransactions.Add(new AccountTransaction
            {
                // ✅ Cash correction = WithdrawFromCash, Account correction = WithdrawFromAccount
                Type = diff > 0
                    ? (isCash ? TransactionType.CashDeposit : TransactionType.DepositToAccount)
                    : (isCash ? TransactionType.WithdrawFromCash : TransactionType.WithdrawFromAccount),
                ByWhom = customerName,
                Amount = Math.Abs(diff),
                TransactionDate = DateTime.Now,
                Remarks = $"{invoiceRef} | {customerName} | {direction} ({(isCash ? "Cash" : "Account")}) | Was: PKR {oldPaid:N2} → Now: PKR {newPaid:N2}",
                CashBalanceAfter = balance.CashBalance,
                BankBalanceAfter = balance.BankBalance
            });

            await db.SaveChangesAsync();
        }

        // ═══════════════════════════════════════════════════════════════════════
        // INVOICE CREATION-PAYMENT EDIT — DELTA ONLY, AND ALWAYS VISIBLE
        //
        // Two rules, both required:
        //
        //   1. The balance only ever moves by (newAmount - oldAmount). Re-saving an
        //      invoice can never re-post money that was already banked.
        //
        //   2. A posted ledger row is never silently rewritten or deleted. Every change
        //      gets its OWN row, dated today, so it shows up at the top of the Account
        //      page. Editing the original row in place kept its original date, so the
        //      row stayed buried far down the list — the balance moved but nothing
        //      appeared, and there was no way to tell what had happened.
        //
        // What gets written:
        //
        //   old == 0, new > 0   → a normal payment row for the full amount (this IS the
        //                         payment), linked to the payment record.
        //   old > 0, changed    → ONE adjustment row for Math.Abs(delta): a deposit when
        //                         the payment went up, a withdrawal when it went down.
        //                         The original row keeps its amount and date so the
        //                         ledger still sums to the correct total; it only gets a
        //                         short note appended saying it was revised.
        //   new == 0            → ONE reversal row for the full old amount. The original
        //                         row stays, so original + reversal = 0.
        //
        // The caller supplies its own db context so this participates in the caller's
        // save. SaveChangesAsync is only called when a new row's generated Id is needed.
        // ═══════════════════════════════════════════════════════════════════════
        public async Task<int?> ApplyInvoicePaymentEditAsync(
            AppDbContext db,
            int? existingTransactionId,
            decimal oldAmount,
            decimal newAmount,
            string customerName,
            string invoiceRef,
            bool isCash,
            string noteSuffix = "",
            DateTime? transactionDate = null)
        {
            // Negative inputs are never valid money amounts; treat them as zero so the
            // delta arithmetic below can never be fed a nonsense value.
            if (oldAmount < 0) oldAmount = 0;
            if (newAmount < 0) newAmount = 0;

            decimal diff = newAmount - oldAmount;

            var balance = await db.AccountBalances.FirstOrDefaultAsync();
            if (balance == null)
            {
                balance = new AccountBalance { CashBalance = 0, BankBalance = 0 };
                db.AccountBalances.Add(balance);
                await db.SaveChangesAsync();
            }

            AccountTransaction? originalTxn = null;
            if (existingTransactionId.HasValue)
                originalTxn = await db.AccountTransactions.FindAsync(existingTransactionId.Value);

            // Nothing changed. Returning the row that still exists also clears a stale
            // link to a transaction that was removed by hand.
            if (diff == 0) return originalTxn?.Id;

            // ── The only place the balance is touched: by the delta, once. ──
            if (isCash) balance.CashBalance += diff;
            else balance.BankBalance += diff;

            string source = isCash ? "Cash" : "Account";
            string suffix = string.IsNullOrWhiteSpace(noteSuffix) ? "" : $" {noteSuffix}";

            // ── Brand new payment: this row IS the payment, so link it. ──
            if (oldAmount <= 0)
            {
                var paymentTxn = new AccountTransaction
                {
                    Type = isCash ? TransactionType.CashDeposit : TransactionType.DepositToAccount,
                    ByWhom = customerName,
                    Amount = newAmount,
                    TransactionDate = transactionDate ?? DateTime.Now,
                    Remarks = $"{invoiceRef} | {customerName} | Invoice payment ({source}){suffix}",
                    CashBalanceAfter = balance.CashBalance,
                    BankBalanceAfter = balance.BankBalance
                };
                db.AccountTransactions.Add(paymentTxn);
                await db.SaveChangesAsync();
                return paymentTxn.Id;
            }

            // ── Revising or removing an existing payment: post a contra entry. ──
            bool removed = newAmount <= 0;
            bool increased = diff > 0;

            string action = removed ? "PAYMENT REMOVED"
                          : increased ? "PAYMENT INCREASED"
                                      : "PAYMENT REDUCED";

            db.AccountTransactions.Add(new AccountTransaction
            {
                Type = increased
                    ? (isCash ? TransactionType.CashDeposit : TransactionType.DepositToAccount)
                    : (isCash ? TransactionType.WithdrawFromCash : TransactionType.WithdrawFromAccount),
                ByWhom = customerName,
                Amount = Math.Abs(diff),
                TransactionDate = DateTime.Now,   // today, so it surfaces in the recent list
                Remarks = $"{invoiceRef} | {customerName} | {action} ({source}) | " +
                          $"Was: PKR {oldAmount:N2} → Now: PKR {newAmount:N2} | " +
                          $"{(increased ? "Added" : "Deducted")}: PKR {Math.Abs(diff):N2}{suffix}",
                CashBalanceAfter = balance.CashBalance,
                BankBalanceAfter = balance.BankBalance
            });

            // Leave the original row's amount and date alone so the ledger still adds up;
            // just note on it that it was revised, so anyone reading that row knows to
            // look for the adjustment.
            if (originalTxn != null)
                originalTxn.Remarks = AppendRevisionNote(
                    originalTxn.Remarks, oldAmount, newAmount);

            // The original row remains the payment's row, so the link stays on it. When
            // the payment is removed entirely the link is cleared, because the caller
            // drops the payment record too.
            return removed ? null : existingTransactionId;
        }

        /// <summary>
        /// Appends (or replaces) a single "revised" marker on a remark, so repeated edits
        /// annotate the row without the text growing without limit.
        /// </summary>
        private static string AppendRevisionNote(string? remarks, decimal oldAmount, decimal newAmount)
        {
            const string marker = " | ⟲ Revised";
            string baseText = remarks ?? string.Empty;

            int existing = baseText.IndexOf(marker, StringComparison.Ordinal);
            if (existing >= 0) baseText = baseText.Substring(0, existing);

            return baseText +
                   $"{marker}: PKR {oldAmount:N2} → PKR {newAmount:N2} " +
                   $"on {DateTime.Now:dd-MMM-yyyy} (see adjustment entry)";
        }

        // ===========================
        // GET TRANSACTIONS
        // ===========================
        public async Task<List<AccountTransaction>> GetRecentTransactionsAsync(int count = 10)
        {
            using var db = new AppDbContext();
            return await db.AccountTransactions
                .OrderByDescending(t => t.TransactionDate)
                .Take(count)
                .ToListAsync();
        }

        public async Task<List<AccountTransaction>> GetTransactionsByDateRangeAsync(
            DateTime from, DateTime to)
        {
            using var db = new AppDbContext();
            return await db.AccountTransactions
                .Where(t => t.TransactionDate.Date >= from.Date &&
                            t.TransactionDate.Date <= to.Date)
                .OrderByDescending(t => t.TransactionDate)
                .ToListAsync();
        }

        // ✅ Returns the set of AccountTransaction IDs that came from an instalment
        // payment — determined via the proper CustomerPaymentHistory.InstalmentId link
        // (not by guessing from Remarks text), so the Account page's Instalment tab is
        // always accurate even if remarks wording ever changes.
        public async Task<HashSet<int>> GetInstalmentTransactionIdsAsync()
        {
            using var db = new AppDbContext();
            var history = await db.CustomerPaymentHistories
                .Where(h => h.InstalmentId != null)
                .Select(h => new { h.CashTransactionId, h.AccountTransactionId })
                .ToListAsync();

            var ids = new HashSet<int>();
            foreach (var h in history)
            {
                if (h.CashTransactionId.HasValue) ids.Add(h.CashTransactionId.Value);
                if (h.AccountTransactionId.HasValue) ids.Add(h.AccountTransactionId.Value);
            }
            return ids;
        }

        // ═══════════════════════════════════════════════════════════════════════
        // INVOICE REFERENCE
        //
        // One place that builds the "INV-0042" string, so the format used when writing
        // a transaction remark and the format used when searching for it can never
        // drift apart.
        // ═══════════════════════════════════════════════════════════════════════
        public static string BuildInvoiceRef(int customerInvoiceId)
            => $"INV-{customerInvoiceId:D4}";

        /// <summary>
        /// Accepts what a user is likely to type — "42", "0042", "INV-42", "inv 0042" —
        /// and returns the invoice id, or null when there is no number in the text.
        /// </summary>
        public static int? ParseInvoiceNumber(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;

            var digits = new string(text.Where(char.IsDigit).ToArray());
            if (digits.Length == 0) return null;

            return int.TryParse(digits, out int id) && id > 0 ? id : null;
        }

        // ═══════════════════════════════════════════════════════════════════════
        // SEARCH BY INVOICE NUMBER
        //
        // Searches the WHOLE ledger, not just the rows the page has loaded. The Account
        // page's default view holds only the 10 most recent transactions, so filtering
        // that list would find nothing for any older invoice.
        //
        // Every remark written for an invoice-related movement starts with the
        // "INV-0042 | ..." reference, so that is what gets matched. The reference is
        // always followed by a separator, which is why the match requires a trailing
        // space (or end of string): a plain Contains would make "INV-1000" also match
        // "INV-10000" once invoice numbers pass four digits.
        // ═══════════════════════════════════════════════════════════════════════
        public async Task<List<AccountTransaction>> SearchByInvoiceAsync(
            int customerInvoiceId,
            DateTime? from = null,
            DateTime? to = null)
        {
            string invRef = BuildInvoiceRef(customerInvoiceId);
            string invRefWithSeparator = invRef + " ";

            using var db = new AppDbContext();

            IQueryable<AccountTransaction> query = db.AccountTransactions.AsNoTracking();

            if (from.HasValue)
                query = query.Where(t => t.TransactionDate >= from.Value.Date);
            if (to.HasValue)
                query = query.Where(t => t.TransactionDate < to.Value.Date.AddDays(1));

            query = query.Where(t => t.Remarks != null &&
                                    (t.Remarks.Contains(invRefWithSeparator) ||
                                     t.Remarks.EndsWith(invRef)));

            return await query
                .OrderByDescending(t => t.TransactionDate)
                .ThenByDescending(t => t.Id)
                .ToListAsync();
        }

        public async Task ClearTransactionHistoryAsync()
        {
            using var db = new AppDbContext();
            db.AccountTransactions.RemoveRange(db.AccountTransactions);
            await db.SaveChangesAsync();
        }
    }
}