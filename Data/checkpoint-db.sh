#!/usr/bin/env bash
set -Eeuo pipefail

db_path="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)/Jobs.db"

if [[ ! -f "$db_path" ]]; then
    printf 'Nie znaleziono bazy: %s\n' "$db_path" >&2
    exit 1
fi

if ! command -v sqlite3 >/dev/null 2>&1; then
    printf 'Brak polecenia sqlite3.\n' >&2
    exit 1
fi

checkpoint_result="$(sqlite3 -batch -noheader -separator '|' "$db_path" 'PRAGMA wal_checkpoint(TRUNCATE);')"
IFS='|' read -r busy log_frames checkpointed_frames <<< "$checkpoint_result"

if [[ ! "$busy" =~ ^[0-9]+$ || ! "$log_frames" =~ ^-?[0-9]+$ || ! "$checkpointed_frames" =~ ^-?[0-9]+$ ]]; then
    printf 'Nie udało się odczytać wyniku checkpointu WAL: %s\n' "$checkpoint_result" >&2
    exit 1
fi

if (( busy != 0 || (log_frames >= 0 && checkpointed_frames < log_frames) )); then
    printf 'Checkpoint WAL nie został ukończony: busy=%s, log_frames=%s, checkpointed_frames=%s.\n' \
        "$busy" "$log_frames" "$checkpointed_frames" >&2
    printf 'Zatrzymaj aplikację i spróbuj ponownie.\n' >&2
    exit 1
fi

if [[ -e "$db_path-wal" || -e "$db_path-shm" ]]; then
    printf 'Checkpoint wykonany, ale pliki WAL/SHM nadal istnieją.\n' >&2
    printf 'Zatrzymaj aplikację, zamknij pozostałe połączenia i uruchom skrypt ponownie.\n' >&2
    exit 1
fi

printf 'Checkpoint zakończony. Zatwierdzone zmiany zapisano w Jobs.db; pliki WAL/SHM nie istnieją.\n'
