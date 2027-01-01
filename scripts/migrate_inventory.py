#!/usr/bin/env python3
"""One-time migration script: export InventoryItems from the monolith SQLite DB
into the standalone inventory-service SQLite database.

Usage:
    python3 scripts/migrate_inventory.py --source /path/to/ordermanager.db --target /path/to/inventory.db
"""

import argparse
import sqlite3
import sys
from pathlib import Path

TARGET_SCHEMA = """
CREATE TABLE IF NOT EXISTS "InventoryItems" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_InventoryItems" PRIMARY KEY AUTOINCREMENT,
    "ProductId" INTEGER NOT NULL,
    "QuantityOnHand" INTEGER NOT NULL,
    "ReorderLevel" INTEGER NOT NULL,
    "WarehouseLocation" TEXT NOT NULL,
    "LastRestocked" TEXT NOT NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_InventoryItems_ProductId" ON "InventoryItems" ("ProductId");
"""


def migrate(source_path: Path, target_path: Path, dry_run: bool = False) -> int:
    if not source_path.exists():
        raise FileNotFoundError(f"Source database not found: {source_path}")

    src_conn = sqlite3.connect(f"file:{source_path}?mode=ro", uri=True)
    src_conn.row_factory = sqlite3.Row
    try:
        rows = src_conn.execute(
            """
            SELECT Id, ProductId, QuantityOnHand, ReorderLevel, WarehouseLocation, LastRestocked
            FROM InventoryItems
            ORDER BY Id
            """
        ).fetchall()
    finally:
        src_conn.close()

    if dry_run:
        print(f"[dry-run] Would migrate {len(rows)} InventoryItems rows from {source_path} to {target_path}")
        for row in rows:
            print(
                f"  Id={row['Id']} ProductId={row['ProductId']} "
                f"Qty={row['QuantityOnHand']} Reorder={row['ReorderLevel']} "
                f"Loc={row['WarehouseLocation']}"
            )
        return len(rows)

    target_path.parent.mkdir(parents=True, exist_ok=True)
    dst_conn = sqlite3.connect(str(target_path))
    try:
        dst_conn.executescript(TARGET_SCHEMA)
        with dst_conn:
            dst_conn.executemany(
                """
                INSERT INTO InventoryItems (Id, ProductId, QuantityOnHand, ReorderLevel, WarehouseLocation, LastRestocked)
                VALUES (?, ?, ?, ?, ?, ?)
                ON CONFLICT(ProductId) DO UPDATE SET
                    QuantityOnHand = excluded.QuantityOnHand,
                    ReorderLevel = excluded.ReorderLevel,
                    WarehouseLocation = excluded.WarehouseLocation,
                    LastRestocked = excluded.LastRestocked
                """,
                [
                    (
                        row["Id"],
                        row["ProductId"],
                        row["QuantityOnHand"],
                        row["ReorderLevel"],
                        row["WarehouseLocation"],
                        row["LastRestocked"],
                    )
                    for row in rows
                ],
            )

        migrated_count = dst_conn.execute("SELECT COUNT(*) FROM InventoryItems").fetchone()[0]
        total_qty = dst_conn.execute("SELECT COALESCE(SUM(QuantityOnHand), 0) FROM InventoryItems").fetchone()[0]
        src_total_qty = sum(row["QuantityOnHand"] for row in rows)
        if migrated_count < len(rows):
            raise RuntimeError(f"Row count mismatch: expected at least {len(rows)}, found {migrated_count}")
        print(
            f"Migrated {len(rows)} rows (total target rows={migrated_count}, "
            f"source_qty_sum={src_total_qty}, target_qty_sum={total_qty}) "
            f"from {source_path} to {target_path}"
        )
        return len(rows)
    finally:
        dst_conn.close()


def main() -> int:
    parser = argparse.ArgumentParser(description="Migrate InventoryItems from monolith SQLite DB to inventory-service DB.")
    parser.add_argument("--source", required=True, type=Path, help="Path to monolith ordermanager.db")
    parser.add_argument("--target", required=True, type=Path, help="Path to inventory-service inventory.db")
    parser.add_argument("--dry-run", action="store_true", help="Print rows without writing to target DB")
    args = parser.parse_args()

    try:
        migrate(args.source, args.target, dry_run=args.dry_run)
        return 0
    except Exception as exc:
        print(f"Migration failed: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
