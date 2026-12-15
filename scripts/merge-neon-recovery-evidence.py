#!/usr/bin/env python3
"""Merge the isolated Neon restore and RLS/API rehearsal into one recovery evidence record."""

from __future__ import annotations

import json
import os
import re
import sys
from pathlib import Path
from typing import Any


def _require(condition: bool, message: str) -> None:
    if not condition:
        raise ValueError(message)


def _nonnegative_int(value: Any, field: str) -> int:
    _require(isinstance(value, int) and not isinstance(value, bool) and value >= 0,
             f"{field} must be a non-negative integer")
    return value


def merge_evidence(recovery: dict[str, Any], migration: dict[str, Any]) -> dict[str, Any]:
    _require(recovery.get("backupSucceeded") is True, "logical backup did not succeed")
    _require(recovery.get("restoreSucceeded") is True, "isolated logical restore did not succeed")
    _require(migration.get("migrationRehearsalSucceeded") is True, "migration/RLS rehearsal did not succeed")
    _require(migration.get("productionDatabaseModified") is False,
             "rehearsal must prove that the live production database was not modified")
    _require(migration.get("apiHealthStatus") == 200, "RLS-enabled API readiness did not return HTTP 200")

    for field in (
        "backupArtifactDigest",
        "backupCompletedAtUtc",
        "measuredRpoSeconds",
        "measuredRestoreDurationSeconds",
        "rpoMeasurementScope",
        "workflowRunUrl",
    ):
        _require(recovery.get(field) == migration.get(field),
                 f"backup and migration evidence do not match on {field}")

    _require(isinstance(recovery.get("backupArtifactDigest"), str)
             and re.fullmatch(r"[a-f0-9]{64}", recovery["backupArtifactDigest"]) is not None,
             "backupArtifactDigest must be a SHA-256 hex digest")
    _require(isinstance(recovery.get("backupCompletedAtUtc"), str)
             and bool(recovery["backupCompletedAtUtc"]), "backupCompletedAtUtc is missing")
    _require(isinstance(recovery.get("workflowRunUrl"), str)
             and re.fullmatch(r"https://github\.com/.+/actions/runs/[0-9]+", recovery["workflowRunUrl"]) is not None,
             "workflowRunUrl must identify the real GitHub Actions run")
    _require(isinstance(recovery.get("rpoMeasurementScope"), str)
             and bool(recovery["rpoMeasurementScope"]), "rpoMeasurementScope is missing")

    rpo = _nonnegative_int(recovery.get("measuredRpoSeconds"), "measuredRpoSeconds")
    restore_duration = _nonnegative_int(
        recovery.get("measuredRestoreDurationSeconds"), "measuredRestoreDurationSeconds"
    )
    rto = _nonnegative_int(migration.get("measuredRtoSeconds"), "measuredRtoSeconds")
    _require(rto >= restore_duration, "end-to-end RTO cannot be shorter than logical restore duration")
    _require(bool(migration.get("rtoMeasurementScope")), "RTO measurement scope is missing")

    _require(migration.get("pointInTimeRecoveryAvailable") is recovery.get("pointInTimeRecoveryAvailable"),
             "provider PITR availability differs between evidence files")
    _require(recovery.get("pointInTimeRecoveryAvailable") is True,
             "Neon managed PITR capability is not recorded as available")
    _require(recovery.get("pointInTimeRecoveryUsedInThisDrill") is False,
             "this drill is a logical-backup restore, not a Neon PITR restore")
    _require(recovery.get("pointInTimeRecoveryVerified") is False,
             "do not claim a dedicated Neon PITR restore drill has been verified")
    _require(migration.get("pointInTimeRecoveryUsedInThisDrill") is False,
             "migration rehearsal must not claim to have used Neon PITR")
    _require(migration.get("pointInTimeRecoveryVerified") is False,
             "migration rehearsal must not claim to have verified a Neon PITR restore")
    for field in (
        "pointInTimeRecoveryHistoryWindowSeconds",
        "pointInTimeRecoveryChangeHistoryLimitBytes",
        "automaticSnapshotScheduleAvailable",
        "manualSnapshotLimit",
        "manualSnapshotCreated",
        "manualSnapshotStorageCostUsdPerGbMonth",
    ):
        _require(migration.get(field) == recovery.get(field),
                 f"provider recovery metadata differs between evidence files on {field}")
    _require(recovery.get("pointInTimeRecoveryHistoryWindowSeconds") == 21600,
             "evidence must match the currently configured six-hour Neon Free history window")
    _require(recovery.get("pointInTimeRecoveryChangeHistoryLimitBytes") == 1073741824,
             "evidence must record the Neon Free 1 GiB change-history limit")
    _require(recovery.get("automaticSnapshotScheduleAvailable") is False,
             "do not claim automated snapshot scheduling on the Neon Free plan")
    _require(recovery.get("manualSnapshotLimit") == 1, "manual snapshot limit does not match Neon Free")
    _require(recovery.get("manualSnapshotCreated") is False,
             "a manual snapshot must not be claimed as created by this workflow")

    tenant_key_tables = _nonnegative_int(migration.get("tenantKeyTableCount"), "tenantKeyTableCount")
    enabled_tables = _nonnegative_int(migration.get("rlsEnabledTables"), "rlsEnabledTables")
    forced_tables = _nonnegative_int(migration.get("rlsForcedTables"), "rlsForcedTables")
    policies = _nonnegative_int(migration.get("tenantPolicyCount"), "tenantPolicyCount")
    _require(tenant_key_tables > 0, "no tenant-keyed tables were found in the restored database")
    _require(enabled_tables >= tenant_key_tables, "RLS-enabled table coverage is incomplete")
    _require(forced_tables >= tenant_key_tables, "FORCE RLS table coverage is incomplete")
    _require(policies > 0, "no tenant RLS policies were installed during rehearsal")
    for field in ("runtimeRoleVerified", "signedRlsContextValid", "forgedBypassRejected",
                  "companyTenantAssignmentsComplete"):
        _require(migration.get(field) is True, f"{field} did not pass")
    _require(migration.get("crossTenantParentLinks") == 0,
             "cross-tenant parent links were found in the restored database")

    merged = dict(recovery)
    merged.update({
        "measuredRpoSeconds": rpo,
        "measuredRestoreDurationSeconds": restore_duration,
        "measuredRtoSeconds": rto,
        "rtoMeasurementScope": migration["rtoMeasurementScope"],
        "rtoVerifiedThroughApiHealth": True,
        "migrationRehearsalSucceeded": True,
        "postRehearsalApiHealthStatus": migration["apiHealthStatus"],
        "postRehearsalRlsEnabledTables": enabled_tables,
        "postRehearsalRlsForcedTables": forced_tables,
        "postRehearsalTenantPolicyCount": policies,
        "postRehearsalTenantKeyTableCount": tenant_key_tables,
        "postRehearsalRuntimeRoleVerified": migration["runtimeRoleVerified"],
        "postRehearsalSignedRlsContextValid": migration["signedRlsContextValid"],
        "postRehearsalForgedBypassRejected": migration["forgedBypassRejected"],
        "postRehearsalCompanyTenantAssignmentsComplete": migration["companyTenantAssignmentsComplete"],
        "postRehearsalCrossTenantParentLinks": migration["crossTenantParentLinks"],
        "productionDatabaseModified": False,
        "recoveryVerificationScope": (
            "production-derived encrypted logical backup restored to an isolated PostgreSQL instance; "
            "current migrations, RLS policies, runtime role and API readiness were then rehearsed on that copy"
        ),
    })
    return merged


def main(argv: list[str] | None = None) -> int:
    args = sys.argv[1:] if argv is None else argv
    if len(args) != 2:
        print("usage: merge-neon-recovery-evidence.py RECOVERY_EVIDENCE.json MIGRATION_REHEARSAL.json",
              file=sys.stderr)
        return 2

    recovery_path = Path(args[0])
    migration_path = Path(args[1])
    try:
        recovery = json.loads(recovery_path.read_text(encoding="utf-8"))
        migration = json.loads(migration_path.read_text(encoding="utf-8"))
        if not isinstance(recovery, dict) or not isinstance(migration, dict):
            raise ValueError("both evidence files must contain JSON objects")
        merged = merge_evidence(recovery, migration)
        temporary_path = recovery_path.with_name(recovery_path.name + ".tmp")
        temporary_path.write_text(json.dumps(merged, indent=2) + "\n", encoding="utf-8")
        os.replace(temporary_path, recovery_path)
    except (OSError, json.JSONDecodeError, ValueError, KeyError) as error:
        print(f"recovery evidence merge rejected: {error}", file=sys.stderr)
        return 1

    print("Merged backup-age RPO and end-to-end RTO with the verified RLS/API rehearsal.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
