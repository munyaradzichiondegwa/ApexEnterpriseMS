using ApexERP.Application.Services;
using ApexERP.Application.Security;
using ApexERP.API.Authorization;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record ImportBankLineRequest(DateTime TransactionDate, string Description, decimal Debit, decimal Credit, string? Reference);

    [Route("api/v1/cashbank")]
    public class CashBankController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;

        public CashBankController(ApexErpDbContext db, GlPostingService gl) => _db = db;

        [HttpGet("accounts")]
        [HasPermission(Permissions.CashBankRead)]
        public async Task<IActionResult> GetAccounts() =>
            Ok(await _db.BankAccounts.Where(b => b.CompanyId == CompanyId).ToListAsync());

        [HttpPost("accounts")]
        [HasPermission(Permissions.CashBankWrite)]
        public async Task<IActionResult> CreateAccount([FromBody] BankAccount b)
        {
            b.CompanyId = CompanyId;
            _db.BankAccounts.Add(b);
            await _db.SaveChangesAsync();
            return Ok(b);
        }

        [HttpGet("accounts/{bankAccountId}/transactions")]
        [HasPermission(Permissions.CashBankRead)]
        public async Task<IActionResult> GetTransactions(Guid bankAccountId) =>
            Ok(await _db.BankTransactions.Where(t => t.CompanyId == CompanyId && t.BankAccountId == bankAccountId)
                .OrderByDescending(t => t.TransactionDate).ToListAsync());

        /// <summary>
        /// Retired legacy ingestion path. It created unjournaled BankTransaction rows and
        /// auto-certified matches using date/amount heuristics, bypassing independent
        /// statement authentication, one-to-one evidence matching and completeness certification.
        /// </summary>
        [HttpPost("accounts/{bankAccountId}/import")]
        [HasPermission(Permissions.CashBankWrite)]
        public IActionResult ImportStatementLines(Guid bankAccountId, List<ImportBankLineRequest> lines) =>
            StatusCode(410, new
            {
                error = "Legacy statement ingestion is disabled. Use the authenticated /api/v1/bank-statements import, authentication, matching and independent completeness-certification workflow."
            });

        /// <summary>Retired because direct reconciliation bypasses authenticated statement evidence.</summary>
        [HttpPost("transactions/{id}/reconcile")]
        [HasPermission(Permissions.ControlsBankRecCertify)]
        public IActionResult ManualReconcile(Guid id) =>
            StatusCode(410, new
            {
                error = "Direct manual reconciliation is disabled. Match an independently authenticated bank statement row and complete independent statement certification."
            });
    }
}
