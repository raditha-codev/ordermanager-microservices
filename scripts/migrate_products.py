#!/usr/bin/env python3
"""One-time migration script: export Products from the monolith SQLite DB
into the standalone product-service SQLite database.

Usage:
    python3 scripts/migrate_products.py --source /path/to/ordermanager.db --target /path/to/products.db
"""

import argparse
from decimal import Decimal
import sqlite3
import sys
from pathlib import Path
from urllib.parse import quote

TARGET_SCHEMA = """
CREATE TABLE IF NOT EXISTS "Products" (
    "Id" INTEGER NOT NULL CONSTRAINT "PK_Products" PRIMARY KEY AUTOINCREMENT,
    "Name" TEXT NOT NULL,
    "Description" TEXT NOT NULL,
    "Category" TEXT NOT NULL,
    "Price" decimal(18,2) NOT NULL,
    "Sku" TEXT NOT NULL,
    "CreatedAt" TEXT NOT NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_Products_Sku" ON "Products" ("Sku");
"""


def _to_cents(value) -> int:
    return int((Decimal(str(value)) * 100).quantize(Decimal("1")))


def migrate(source_path: Path, target_path: Path, dry_run: bool = False) -> int:
    if not source_path.exists():
        raise FileNotFoundError(f"Source database not found: {source_path}")

    src_uri = f"file:{quote(str(source_path.resolve()), safe='/:')}?mode=ro"
    src_conn = sqlite3.connect(src_uri, uri=True)
    src_conn.row_factory = sqlite3.Row
    try:
        rows = src_conn.execute(
            """
            SELECT Id, Name, Description, Category, Price, Sku, CreatedAt
            FROM Products
            ORDER BY Id
            """
        ).fetchall()
        try:
            seq_row = src_conn.execute(
                "SELECT seq FROM sqlite_sequence WHERE name = 'Products'"
            ).fetchone()
            src_seq = seq_row[0] if seq_row else 0
        except sqlite3.OperationalError:
            src_seq = 0
    finally:
        src_conn.close()

    if dry_run:
        print(f"[dry-run] Would migrate {len(rows)} Products rows from {source_path} to {target_path}")
        for row in rows:
            print(
                f"  Id={row['Id']} Sku={row['Sku']} Name={row['Name']} "
                f"Category={row['Category']} Price={row['Price']}"
            )
        return len(rows)

    target_path.parent.mkdir(parents=True, exist_ok=True)
    dst_conn = sqlite3.connect(str(target_path))
    try:
        dst_conn.executescript(TARGET_SCHEMA)
        with dst_conn:
            dst_conn.execute("DELETE FROM Products")
            dst_conn.executemany(
                """
                INSERT INTO Products (Id, Name, Description, Category, Price, Sku, CreatedAt)
                VALUES (?, ?, ?, ?, ?, ?, ?)
                """,
                [
                    (
                        row["Id"],
                        row["Name"],
                        row["Description"],
                        row["Category"],
                        row["Price"],
                        row["Sku"],
                        row["CreatedAt"],
                    )
                    for row in rows
                ],
            )
            high_water = max([src_seq] + [row["Id"] for row in rows])
            if high_water > 0:
                updated = dst_conn.execute(
                    "UPDATE sqlite_sequence SET seq = MAX(seq, ?) WHERE name = 'Products'",
                    (high_water,),
                ).rowcount
                if updated == 0:
                    dst_conn.execute(
                        "INSERT INTO sqlite_sequence (name, seq) VALUES ('Products', ?)",
                        (high_water,),
                    )
            migrated_count = dst_conn.execute("SELECT COUNT(*) FROM Products").fetchone()[0]
            target_prices = dst_conn.execute("SELECT Price FROM Products").fetchall()
            src_total_cents = sum(_to_cents(row["Price"]) for row in rows)
            target_total_cents = sum(_to_cents(r[0]) for r in target_prices)
            if migrated_count != len(rows):
                raise RuntimeError(f"Row count mismatch: expected {len(rows)}, found {migrated_count}")
            if target_total_cents != src_total_cents:
                raise RuntimeError(
                    f"Price sum mismatch (cents): expected {src_total_cents}, found {target_total_cents}"
                )
        print(
            f"Migrated {len(rows)} rows (total target rows={migrated_count}, "
            f"source_price_sum={Decimal(src_total_cents) / 100:.2f}, "
            f"target_price_sum={Decimal(target_total_cents) / 100:.2f}) "
            f"from {source_path} to {target_path}"
        )
        return len(rows)
    finally:
        dst_conn.close()


def main() -> int:
    parser = argparse.ArgumentParser(description="Migrate Products from monolith SQLite DB to product-service DB.")
    parser.add_argument("--source", required=True, type=Path, help="Path to monolith ordermanager.db")
    parser.add_argument("--target", required=True, type=Path, help="Path to product-service products.db")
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
