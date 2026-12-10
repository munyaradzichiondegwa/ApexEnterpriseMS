# ERP module ownership and navigation review

**Status:** Navigation consolidation implemented on the feature branch; deeper permission and workflow ownership review remains in progress.

## Design decision

ApexERP should expose business capabilities through the module that owns the business process. A control is not automatically a separate ERP module. The underlying services, APIs, data entities, approval permissions and audit records may remain distinct where separation of duties or governance requires it.

The navigation should minimise context switching without weakening authorisation or control independence.

## Ownership map

| Capability | Owning module / entry point | Treatment |
|---|---|---|
| Supplier payment runs, supplier bank-change verification, three-way matching, supplier-statement reconciliation, withholding schedules | Accounts Payable | Embedded as the **Controls** tab in Accounts Payable. The dedicated route remains as a compatibility/deep-link entry point. |
| Credit limits and overrides, credit notes, expected credit loss, customer statements | Accounts Receivable | Embedded as the **Controls** tab in Accounts Receivable. The dedicated route remains as a compatibility/deep-link entry point. |
| Bank reconciliation certification, petty cash and short-term cash forecast | Cash & Bank | Embedded in the **Reconciliation & Cash Controls** tab. The workspace is available to Cash & Bank users; independent certification and petty-cash approval actions still require their specific Controls permissions. |
| AP/AR/Inventory/Fixed Assets/Payroll/Bank sub-ledger-to-GL reconciliation | General Ledger / Accounting Controls | Cross-module control, surfaced from General Ledger. It remains governed by Controls permissions and independent sign-off. |
| Accruals and prepayments | General Ledger / period accounting, with supplier context from AP | Shared accounting process workspace is linked from GL and AP; it is not a top-level navigation module. |
| IFRS 15 revenue contracts and recognition | Accounts Receivable | Shared process workspace is linked from AR. |
| IAS 36 impairment | Fixed Assets | Shared process workspace is linked from Fixed Assets. |
| IAS 2 inventory valuation/write-downs | Inventory | Shared process workspace is linked from Inventory. |

## Implemented in this increment

- Removed **Accounting Automation**, **Payables Controls**, **Receivables Controls** and **Reconciliation** from the top-level sidebar.
- Updated dashboard ageing shortcuts to open Accounts Receivable and Accounts Payable, and replaced the generic reconciliation shortcut with Cash & Bank and General Ledger entry points.
- Embedded the AP control workspace in Accounts Payable and the AR control workspace in Accounts Receivable by extracting reusable components; their existing direct routes remain available.
- Embedded bank certification, petty cash and cash forecasting under Cash & Bank.
- Narrowed the standalone reconciliation route to cross-module sub-ledger-to-GL reconciliation and surfaced it from General Ledger.
- Renamed the shared automation screen to **Accounting process workspace** and added permission-aware entry links from its owning modules.
- Preserved the existing API endpoints and server-side permission checks. Hiding a navigation entry or embedding a component does not grant API access.
- Aligned bank-reconciliation preparation, petty-cash setup/voucher creation and cash-forecast read access with Cash & Bank permissions; bank certification and petty-cash approval/replenishment retain separate Controls permissions.
- Aligned shared accrual/prepayment, revenue, impairment and inventory valuation endpoints with their owning GL, AR, Fixed Assets and Inventory module permissions. Independent approval remains under Controls.

## Important distinction: UI ownership versus control ownership

The Accounts Payable and Accounts Receivable control workspaces are now embedded in their parent modules, but the service layer and approval rules remain separate. Payment authorisation, bank-detail verification, credit overrides, expected-credit-loss approval and statement reconciliation retain their existing server-side controls.

Similarly, cash reconciliation screens are grouped under Cash & Bank for usability, but bank certification and petty-cash approval still require their designated Controls permissions. Cross-ledger reconciliation remains a cross-functional control, not merely a bank function.

## Remaining review items

1. Review the remaining API permission matrix and role templates to confirm module-level access is aligned to business ownership without weakening maker-checker, independent certification or segregation-of-duties requirements.
2. Review all remaining navigation entries for other controls/workflows that should be embedded (for example period close, audit, exceptions, governance and approvals). These are not automatically removable: some are genuinely cross-module control-plane capabilities.
3. Verify every embedded workflow against role-specific permissions, API 403 behaviour, mobile navigation, and route-level access.
4. Run frontend type-check, tests and production build, plus backend permission/integration tests. Do not call the consolidation complete until those checks pass.

## Non-goals

- No database schema or production data changes.
- No changes to tenant/company isolation.
- No removal of API endpoints, audit events, approval stages or maker-checker controls.
- No automatic grant of Controls permissions to AP, AR or Cash & Bank users.
