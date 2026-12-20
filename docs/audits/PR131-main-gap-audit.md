# PR #131 overlap audit

Baseline: main; candidate: a705d52206ec2cfd308d7b76b1255a5f32349882. PR #131 was closed without merge. This is an initial source comparison, not acceptance evidence.

## Identical files
- InventoryController, FixedAssetsController, FixedAssetService.
- Inventory, Manufacturing, Projects, Supply Chain and Fixed Assets frontend pages.
- TenantSessionRuntimeRoleIntegrationTests.

## Changed files
Main contains additional manufacturing WIP reconciliation, project payroll allocation, procurement lifecycle reconciliation and AP reversal methods. Do not overwrite these files with the candidate versions. Inventory and supply-chain service signatures and posting dimensions also differ; review behavior, not just method names. Test files and README have diverged.

## Remaining audit and implementation
- Compare changed service bodies, endpoint contracts and test assertions for behavioral regressions or candidate-only capabilities.
- Audit warehouse-level balances, transfers, counts, reservations, returns and lot/serial/expiry controls.
- Audit production routing, capacity, quality, scrap/rework and variance; supplier qualification, GRN reversal and match exceptions.
- Audit fixed-asset components, impairment and physical verification; project milestones, dependencies, cost journals and closeout.
- Implement only verified missing capabilities, preserving accepted mainline behavior. Add positive and negative PostgreSQL, tenant isolation, permission and browser acceptance; verify exact head before merge.

The historical PR description lists gaps at the time it was written; it is not proof that each remains missing today. No implementation or acceptance is claimed by this audit.
