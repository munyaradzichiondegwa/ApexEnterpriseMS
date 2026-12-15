#!/usr/bin/env python3
"""Regression tests for merging Neon logical-restore and RLS/API rehearsal evidence."""

import importlib.util
import unittest
from pathlib import Path

SCRIPT = Path(__file__).with_name("merge-neon-recovery-evidence.py")
SPEC = importlib.util.spec_from_file_location("merge_neon_recovery_evidence", SCRIPT)
MODULE = importlib.util.module_from_spec(SPEC)
assert SPEC and SPEC.loader
SPEC.loader.exec_module(MODULE)


def fixtures():
    recovery = {
        "schemaVersion": 1,
        "databaseService": "neon-managed",
        "backupSucceeded": True,
        "restoreSucceeded": True,
        "backupCompletedAtUtc": "2026-12-14T17:18:16Z",
        "restoreStartedAtUtc": "2026-12-14T17:19:00Z",
        "restoreCompletedAtUtc": "2026-12-14T17:19:01Z",
        "measuredRpoSeconds": 44,
        "measuredRestoreDurationSeconds": 1,
        "rpoMeasurementScope": "age of backup at restore start; not maximum loss window",
        "backupCadence": "daily encrypted logical backup",
        "pointInTimeRecoveryAvailable": True,
        "pointInTimeRecoveryUsedInThisDrill": False,
        "pointInTimeRecoveryVerified": False,
        "pointInTimeRecoveryHistoryWindowSeconds": 21600,
        "pointInTimeRecoveryChangeHistoryLimitBytes": 1073741824,
        "automaticSnapshotScheduleAvailable": False,
        "manualSnapshotLimit": 1,
        "manualSnapshotCreated": False,
        "manualSnapshotStorageCostUsdPerGbMonth": 0.09,
        "workflowRunUrl": "https://github.com/example/repo/actions/runs/123",
        "backupArtifactDigest": "a" * 64,
    }
    migration = {
        "apiHealthStatus": 200,
        "backupArtifactDigest": "a" * 64,
        "backupCompletedAtUtc": "2026-12-14T17:18:16Z",
        "backupCadence": "daily encrypted logical backup",
        "companyCount": 4,
        "companyTenantAssignmentsComplete": True,
        "crossTenantParentLinks": 0,
        "forgedBypassRejected": True,
        "measuredRestoreDurationSeconds": 1,
        "measuredRpoSeconds": 44,
        "measuredRtoSeconds": 58,
        "migrationRehearsalSucceeded": True,
        "pointInTimeRecoveryAvailable": True,
        "pointInTimeRecoveryUsedInThisDrill": False,
        "pointInTimeRecoveryVerified": False,
        "pointInTimeRecoveryHistoryWindowSeconds": 21600,
        "pointInTimeRecoveryChangeHistoryLimitBytes": 1073741824,
        "automaticSnapshotScheduleAvailable": False,
        "manualSnapshotLimit": 1,
        "manualSnapshotCreated": False,
        "manualSnapshotStorageCostUsdPerGbMonth": 0.09,
        "rpoMeasurementScope": "age of backup at restore start; not maximum loss window",
        "rlsEnabledTables": 163,
        "rlsForcedTables": 163,
        "rtoMeasurementScope": "restore start through RLS-enabled API readiness",
        "runtimeRoleVerified": True,
        "signedRlsContextValid": True,
        "tenantKeyTableCount": 139,
        "tenantPolicyCount": 161,
        "workflowRunUrl": "https://github.com/example/repo/actions/runs/123",
        "productionDatabaseModified": False,
    }
    return recovery, migration


class MergeNeonRecoveryEvidenceTests(unittest.TestCase):
    def test_merges_end_to_end_rto_and_post_rehearsal_controls(self):
        recovery, migration = fixtures()
        result = MODULE.merge_evidence(recovery, migration)
        self.assertEqual(result["measuredRestoreDurationSeconds"], 1)
        self.assertEqual(result["measuredRtoSeconds"], 58)
        self.assertEqual(result["measuredRpoSeconds"], 44)
        self.assertTrue(result["rtoVerifiedThroughApiHealth"])
        self.assertEqual(result["postRehearsalRlsEnabledTables"], 163)
        self.assertEqual(result["postRehearsalTenantPolicyCount"], 161)
        self.assertFalse(result["pointInTimeRecoveryUsedInThisDrill"])
        self.assertFalse(result["pointInTimeRecoveryVerified"])

    def test_rejects_backup_digest_mismatch(self):
        recovery, migration = fixtures()
        migration["backupArtifactDigest"] = "b" * 64
        with self.assertRaisesRegex(ValueError, "backupArtifactDigest"):
            MODULE.merge_evidence(recovery, migration)

    def test_rejects_rpo_mismatch(self):
        recovery, migration = fixtures()
        migration["measuredRpoSeconds"] = 45
        with self.assertRaisesRegex(ValueError, "measuredRpoSeconds"):
            MODULE.merge_evidence(recovery, migration)

    def test_rejects_rto_shorter_than_database_restore(self):
        recovery, migration = fixtures()
        migration["measuredRtoSeconds"] = 0
        with self.assertRaisesRegex(ValueError, "shorter"):
            MODULE.merge_evidence(recovery, migration)

    def test_rejects_failed_api_readiness(self):
        recovery, migration = fixtures()
        migration["apiHealthStatus"] = 503
        with self.assertRaisesRegex(ValueError, "HTTP 200"):
            MODULE.merge_evidence(recovery, migration)

    def test_rejects_incomplete_rls_coverage(self):
        recovery, migration = fixtures()
        migration["rlsForcedTables"] = 138
        with self.assertRaisesRegex(ValueError, "FORCE RLS"):
            MODULE.merge_evidence(recovery, migration)

    def test_rejects_invalid_tenant_context_controls(self):
        recovery, migration = fixtures()
        migration["forgedBypassRejected"] = False
        with self.assertRaisesRegex(ValueError, "forgedBypassRejected"):
            MODULE.merge_evidence(recovery, migration)

    def test_rejects_claim_that_this_was_a_pitr_restore(self):
        recovery, migration = fixtures()
        recovery["pointInTimeRecoveryUsedInThisDrill"] = True
        with self.assertRaisesRegex(ValueError, "logical-backup"):
            MODULE.merge_evidence(recovery, migration)


if __name__ == "__main__":
    unittest.main(verbosity=2)
