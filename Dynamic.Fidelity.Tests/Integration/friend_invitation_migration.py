"""Validate the generated referral migration against synthetic legacy data.

Generate the SQL with dotnet ef migrations script
20261025155713_AddTicketUsageWindows 20261107091328_AddFriendInvitations
--context DynamicFidelityDbContext, then pass --sql PATH.
Uses an isolated dynamic_referral_migration_<uuid> schema and removes it on exit.
"""
import argparse
import pathlib
import subprocess
import uuid

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--client', default='mariadb')
parser.add_argument('--host', default='127.0.0.1')
parser.add_argument('--port', default='3306')
parser.add_argument('--user', default='root')
parser.add_argument('--sql', required=True)
args = parser.parse_args()
schema = 'dynamic_referral_migration_' + uuid.uuid4().hex
command = [args.client, '--batch', '--skip-column-names', '--host=' + args.host,
           '--port=' + args.port, '--user=' + args.user]


def sql(statement, database=True, error=None):
    result = subprocess.run(command + ([schema] if database else []), input=statement,
                            text=True, encoding='utf-8', capture_output=True)
    if error:
        assert result.returncode != 0 and error in result.stderr, result.stderr
    else:
        assert result.returncode == 0, result.stderr
    return result.stdout.strip()


try:
    sql(f'CREATE DATABASE {schema} CHARACTER SET utf8mb4;', database=False)
    sql('''CREATE TABLE fidelity_tickets (
        Id CHAR(36) CHARACTER SET ascii PRIMARY KEY,
        NegocioId CHAR(36) CHARACTER SET ascii NOT NULL,
        EsPlantilla BOOLEAN NOT NULL, Activo BOOLEAN NOT NULL,
        CategoriaEnvioEspecial VARCHAR(48) NOT NULL
    ) ENGINE=InnoDB;
    CREATE TABLE __EFMigrationsHistory (MigrationId VARCHAR(150) PRIMARY KEY,
        ProductVersion VARCHAR(32) NOT NULL);
    INSERT INTO fidelity_tickets VALUES
        ('a','business',1,1,'InvitacionClienteNuevo'),
        ('b','business',1,1,'InvitacionClienteNuevo'),
        ('c','business',1,0,'InvitacionClienteNuevo'),
        ('d','business',0,1,'InvitacionClienteNuevo'),
        ('e','business',0,1,'InvitacionClienteNuevo'),
        ('f','other',1,1,'InvitacionClienteNuevo');''')
    sql(pathlib.Path(args.sql).read_text(encoding='utf-8-sig'))
    assert sql('SELECT COUNT(*) FROM fidelity_tickets;') == '6'
    assert sql('SELECT COUNT(*) FROM fidelity_tickets WHERE EsPlantilla=1 AND Activo=1;') == '2'
    assert sql('SELECT COUNT(*) FROM fidelity_tickets WHERE EsPlantilla=0 AND Activo=1;') == '2'
    assert sql("SELECT Id FROM fidelity_tickets WHERE NegocioId='business' AND EsPlantilla=1 AND Activo=1;") == 'a'
    sql("UPDATE fidelity_tickets SET Activo=1 WHERE Id='b';", error='Duplicate entry')
    sql("SET sql_mode=CONCAT(@@sql_mode, ',PAD_CHAR_TO_FULL_LENGTH'); SELECT COUNT(*) FROM fidelity_tickets;")
    assert sql('SELECT COUNT(*) FROM fidelity_referral_invitations;') == '0'
    print('PASS: generated migration preserves all legacy tickets, selects one active template per business, and blocks duplicate activation')
finally:
    sql(f'DROP DATABASE IF EXISTS {schema};', database=False)
