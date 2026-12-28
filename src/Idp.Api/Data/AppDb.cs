using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Idp.Api.Data;

public sealed class AppDb : DbContext
{
    public AppDb(DbContextOptions<AppDb> options) : base(options) { }

    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentField> DocumentFields => Set<DocumentField>();
    public DbSet<DocumentRow> DocumentRows => Set<DocumentRow>();
    public DbSet<Workbook> Workbooks => Set<Workbook>();
    public DbSet<Export> Exports => Set<Export>();
    public DbSet<ExportItem> ExportItems => Set<ExportItem>();
    public DbSet<Register> Registers => Set<Register>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Document>(e =>
        {
            e.HasIndex(d => d.Status);
            e.HasIndex(d => d.Sha256);
            e.HasIndex(d => d.DuplicateKey);
            e.HasMany(d => d.Fields).WithOne().HasForeignKey(f => f.DocumentId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(d => d.Rows).WithOne().HasForeignKey(r => r.DocumentId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<DocumentField>().HasIndex(f => new { f.DocumentId, f.Name }).IsUnique();
        b.Entity<Export>(e =>
        {
            e.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.ExportId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Workbook>().WithMany().HasForeignKey(x => x.SourceWorkbookId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Workbook>().WithMany().HasForeignKey(x => x.ResultWorkbookId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<ExportItem>().HasIndex(i => i.DocumentId);
        b.Entity<AuditLog>().HasIndex(a => a.DocumentId);
    }

    /// <summary>EnsureCreated does not add tables to a database made by an earlier version, so later tables are added here.</summary>
    public void Prepare()
    {
        Database.EnsureCreated();
        Database.ExecuteSqlRaw(@"CREATE TABLE IF NOT EXISTS ""Registers"" (
            ""Id"" TEXT NOT NULL CONSTRAINT ""PK_Registers"" PRIMARY KEY, ""Name"" TEXT NOT NULL, ""FilePath"" TEXT NOT NULL, ""Sheet"" TEXT NOT NULL,
            ""HeaderRow"" INTEGER NOT NULL, ""TypeId"" TEXT NOT NULL, ""Mode"" TEXT NOT NULL, ""MappingJson"" TEXT NOT NULL, ""HeadersJson"" TEXT NOT NULL,
            ""CreatedAt"" TEXT NOT NULL, ""LastWrittenAt"" TEXT NULL)");
    }

    /// <summary>SQLite does not keep the time zone; without this the browser would read UTC times as local ones.</summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder c) => c.Properties<DateTime>().HaveConversion<UtcConverter>();

    private sealed class UtcConverter : ValueConverter<DateTime, DateTime>
    {
        public UtcConverter() : base(v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc)) { }
    }
}
