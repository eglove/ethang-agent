using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace eThangAgent.Storage.ACL.Ef.Migrations;

/// <summary>Stands for the schema the legacy migration table produces, and for nothing else.
///     <para>IT IS RECORDED AS APPLIED, NEVER RUN. Every database that reaches the handover
///     already has this schema - the legacy table either just built it or found it built - so
///     the DDL a generator would emit here would fail on tables that already exist.</para>
///     <para>THE SNAPSHOT BESIDE IT IS THE POINT. <c>AppDbContextModelSnapshot</c> describes the
///     whole database, so the next <c>migrations add</c> diffs against the real schema and
///     emits only the change, instead of trying to create everything a second time.</para></summary>
public partial class _20261210174246_InitialCreate : Migration
{
  /// <summary>Nothing to apply: the schema this migration names is already there.</summary>
  /// <param name="migrationBuilder">The migration builder.</param>
  protected override void Up(MigrationBuilder migrationBuilder) => _ = migrationBuilder;

  /// <summary>Nothing to revert: this migration is never the last one applied.</summary>
  /// <param name="migrationBuilder">The migration builder.</param>
  protected override void Down(MigrationBuilder migrationBuilder) => _ = migrationBuilder;
}
