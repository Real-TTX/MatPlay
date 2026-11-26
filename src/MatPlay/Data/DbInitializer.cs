using MatPlay.Services;
using Microsoft.EntityFrameworkCore;

namespace MatPlay.Data;

/// <summary>
/// Schema anlegen, für bestehende Datenbanken nachziehen (EnsureCreated legt neue Tabellen/Spalten nicht nach) und den Admin seeden.
/// Läuft bei jedem Start und mehrfach ohne Schaden.
/// </summary>
public static class DbInitializer
{
    public static void Initialize(AppDbContext db, int playerCodeLength, ILogger logger)
    {
        db.Database.EnsureCreated();
        Upgrade(db, playerCodeLength);
        SeedAdmin(db, logger);
    }

    /// <summary>Mini-Schema-Upgrade: neue Tabellen, Spalten und Indizes für ältere Datenbanken, danach Backfills.</summary>
    public static void Upgrade(AppDbContext db, int playerCodeLength)
    {
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "UserFavorite" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_UserFavorite" PRIMARY KEY AUTOINCREMENT,
                "CreateDate" TEXT NOT NULL,
                "CreateUserId" INTEGER NULL,
                "UpdateDate" TEXT NOT NULL,
                "UpdateUserId" INTEGER NULL,
                "UpdateState" INTEGER NOT NULL,
                "UserId" INTEGER NOT NULL,
                "PresetKey" TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_UserFavorite_UserId_PresetKey"
                ON "UserFavorite" ("UserId", "PresetKey");
            """);
        db.Database.ExecuteSqlRaw("""
            CREATE TABLE IF NOT EXISTS "SavedPlayer" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_SavedPlayer" PRIMARY KEY AUTOINCREMENT,
                "CreateDate" TEXT NOT NULL,
                "CreateUserId" INTEGER NULL,
                "UpdateDate" TEXT NOT NULL,
                "UpdateUserId" INTEGER NULL,
                "UpdateState" INTEGER NOT NULL,
                "OwnerUserId" INTEGER NULL,
                "OwnerSessionId" INTEGER NULL,
                "Name" TEXT NOT NULL,
                "LastUsedDate" TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_SavedPlayer_OwnerUserId" ON "SavedPlayer" ("OwnerUserId");
            CREATE INDEX IF NOT EXISTS "IX_SavedPlayer_OwnerSessionId" ON "SavedPlayer" ("OwnerSessionId");
            """);
        // Spalten-Upgrades: ALTER schlägt fehl, wenn die Spalte schon existiert
        foreach (var alter in new[]
        {
            """ALTER TABLE "User" ADD COLUMN "MustChangePassword" INTEGER NOT NULL DEFAULT 0;""",
            """ALTER TABLE "GamePlayer" ADD COLUMN "SavedPlayerId" INTEGER NULL;""",
            """ALTER TABLE "SavedPlayer" ADD COLUMN "Code" TEXT NOT NULL DEFAULT '';""",
            """ALTER TABLE "SavedPlayer" ADD COLUMN "Color" TEXT NOT NULL DEFAULT '';""",
            """ALTER TABLE "Game" ADD COLUMN "PresetKey" TEXT NULL;""",
            // Anmeldung über MatIdentity: sub des Benutzers, ID-Token der Session (für die Abmeldung dort)
            """ALTER TABLE "User" ADD COLUMN "ExternalSubject" TEXT NULL;""",
            """ALTER TABLE "UserSession" ADD COLUMN "IdentityToken" TEXT NULL;""",
            // Back-Channel-Logout (MatPlatform 1.4.0): sid der Session bei MatIdentity
            """ALTER TABLE "UserSession" ADD COLUMN "IdentitySessionId" TEXT NULL;""",
        })
        {
            try
            {
                db.Database.ExecuteSqlRaw(alter);
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                // Spalte existiert bereits
            }
        }
        db.Database.ExecuteSqlRaw("""
            CREATE UNIQUE INDEX IF NOT EXISTS "IX_User_ExternalSubject" ON "User" ("ExternalSubject");
            CREATE INDEX IF NOT EXISTS "IX_UserSession_IdentitySessionId" ON "UserSession" ("IdentitySessionId");
            """);

        // Backfill: Kürzel und Farben für bestehende Spielerprofile vergeben
        if (db.SavedPlayers.Any(p => p.UpdateState != UpdateStates.Deleted && (p.Code == "" || p.Color == "")))
        {
            var all = db.SavedPlayers.Where(p => p.UpdateState != UpdateStates.Deleted).ToList();
            foreach (var group in all.GroupBy(p => (p.OwnerUserId, p.OwnerSessionId)))
            {
                var codes = group.Where(p => p.Code != "").Select(p => p.Code).ToList();
                var colors = group.Where(p => p.Color != "").Select(p => p.Color).ToList();
                foreach (var player in group)
                {
                    if (player.Code == "")
                    {
                        player.Code = SavedPlayerService.GenerateCode(player.Name, codes, playerCodeLength);
                        codes.Add(player.Code);
                    }
                    if (player.Color == "")
                    {
                        player.Color = SavedPlayerService.NextColor(colors);
                        colors.Add(player.Color);
                    }
                }
            }
            db.SaveChanges();
        }
    }

    /// <summary>Die Variable mit dem Passwort des angelegten Admins (Installation ohne Einrichten: Mattiverse setzt einen erzeugten Wert).</summary>
    public const string AdminPasswordVariable = "MATPLAY_ADMIN_PASSWORD";

    /// <summary>
    /// Legt den Admin <c>admin</c> an, wenn es noch keinen Benutzer gibt: mit dem Passwort aus <c>MATPLAY_ADMIN_PASSWORD</c> (dann ohne erzwungene
    /// Änderung), sonst wie bisher admin/admin mit erzwungener Passwort-Änderung beim ersten Login. Ein bestehendes Konto wird nie geändert.
    /// </summary>
    public static void SeedAdmin(AppDbContext db, ILogger logger)
    {
        if (db.Users.Any()) return;

        var given = Environment.GetEnvironmentVariable(AdminPasswordVariable);
        var headless = !string.IsNullOrWhiteSpace(given);

        db.Users.Add(new User
        {
            Username = "admin",
            DisplayName = "Administrator",
            Role = Roles.Admin,
            PasswordHash = PasswordHasher.Hash(headless ? given! : "admin"),
            MustChangePassword = !headless,
        });
        db.SaveChanges();

        if (headless)
        {
            logger.LogInformation("Admin-Benutzer admin angelegt, Passwort aus {Variable}.", AdminPasswordVariable);
        }
        else
        {
            logger.LogWarning("Admin-Benutzer angelegt: admin / admin – Passwort bitte ändern!");
        }
    }
}
