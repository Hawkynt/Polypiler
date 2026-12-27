using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Backends.PowerBasic.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.PowerBasic;

public static partial class PowerBasicEmitter {

  private sealed partial class Writer {

    /// <summary>Whether regions are released (O0503); without, every allocation stays until the program ends.</summary>
    public bool Releases { get; init; }

    /// <summary>Which functions of the module are regions (#3815), once the module is known and when <see cref="Releases"/>.</summary>
    private AllocationEscape? _escape;

    /// <summary>The procedures of the regions, by name, and where their marks go: after their declarations and the call of the initializer.</summary>
    private readonly Dictionary<string, (int At, string Function)> _regions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The names of the procedures that release the objects of a pool from a mark on, by the pool's store.</summary>
    private readonly Dictionary<string, string> _releases = new(StringComparer.Ordinal);

    /// <summary>The names of the marks, one local per top, by the top they keep.</summary>
    private readonly Dictionary<string, string> _marks = new(StringComparer.Ordinal);

    /// <summary>
    /// The lines of the opt report about regions: <c>region: f released …</c> for a function whose
    /// pools are rolled back when it returns, <c>region: f kept: …</c> with the first escape for one
    /// that allocates and is no region.
    /// </summary>
    public List<string> RegionReport { get; } = [];

    /// <summary>Records that the procedure written for a function is a region whose marks go at <paramref name="at"/>.</summary>
    private void Region(IrFunction function, string procedure, int at) {
      if (this._escape is not { } escape)
        return;
      var reason = escape.Reason(function.Name);
      if (reason is null)
        this._regions[procedure] = (at, function.Name);
      else if (reason != "allocates nothing")
        this.RegionReport.Add($"region: {function.Name} kept: {reason}");
    }

    /// <summary>
    /// The tops a region marks and rolls back, each with what restores it: the objects of each pool
    /// through the procedure that zeroes their records and empties their strings, the elements of a
    /// store of strings through one that empties them, and the elements of any other store and the
    /// table of sequences by setting the top back.
    /// </summary>
    private List<(string Top, string Mark, Func<PbExpression, PbStatement> Restore)> Tops() {
      var tops = new List<(string, string, Func<PbExpression, PbStatement>)>();
      string MarkOf(string top) {
        if (!this._marks.TryGetValue(top, out var mark))
          this._marks[top] = mark = this.Take("PlyMark" + top[3..]);
        return mark;
      }

      foreach (var pool in this._poolList) {
        if (!this._releases.TryGetValue(pool.Store, out var release))
          this._releases[pool.Store] = release = this.Take("PlyFree" + pool.Store[6..]);
        tops.Add((pool.Top, MarkOf(pool.Top), mark => new PbCallStatement(release, [mark])));
      }

      foreach (var store in this._stores.Values) {
        var top = store.Names["{Top}"];
        if (store.Storage == "STRING") {
          if (!this._releases.TryGetValue(store.Names["{A}"], out var release))
            this._releases[store.Names["{A}"]] = release = this.Take("PlyLFree" + store.Stem);
          tops.Add((top, MarkOf(top), mark => new PbCallStatement(release, [mark])));
        } else {
          tops.Add((top, MarkOf(top), mark => new PbAssign(new PbName(top), mark)));
        }
      }

      if (this._sequences is { } names) {
        var top = names["{SeqTop}"];
        tops.Add((top, MarkOf(top), mark => new PbAssign(new PbName(top), mark)));
      }

      return tops;
    }

    /// <summary>The procedures of the module with every region's marks taken at its start and its tops rolled back before each of its exits and at its end.</summary>
    private List<PbProcedure> Released(List<PbProcedure> procedures) {
      if (this._regions.Count == 0)
        return procedures;
      var tops = this.Tops();
      if (tops.Count == 0)
        return procedures;

      var result = new List<PbProcedure>();
      foreach (var procedure in procedures) {
        if (!this._regions.TryGetValue(procedure.Name, out var region)) {
          result.Add(procedure);
          continue;
        }

        List<PbStatement> Rollback() => [.. tops.Select(top => top.Restore(new PbName(top.Mark)))];
        IReadOnlyList<PbStatement> Exits(IReadOnlyList<PbStatement> statements) {
          var rewritten = new List<PbStatement>();
          foreach (var statement in statements) {
            switch (statement) {
              case PbExit { Kind: "SUB" or "FUNCTION" }:
                rewritten.AddRange(Rollback());
                rewritten.Add(statement);
                break;
              case PbIf conditional:
                rewritten.Add(conditional with {
                  Branches = [.. conditional.Branches.Select(branch => branch with { Body = Exits(branch.Body) })],
                  Else = conditional.Else is { } otherwise ? Exits(otherwise) : null
                });
                break;
              case PbSelect choice:
                rewritten.Add(choice with {
                  Cases = [.. choice.Cases.Select(section => section with { Body = Exits(section.Body) })],
                  Else = choice.Else is { } fallback ? Exits(fallback) : null
                });
                break;
              case PbDoLoop loop:
                rewritten.Add(loop with { Body = Exits(loop.Body) });
                break;
              default:
                rewritten.Add(statement);
                break;
            }
          }

          return rewritten;
        }

        var body = procedure.Body.ToList();
        var head = body.Take(region.At).ToList();
        var marks = tops.Select(top => (PbStatement)new PbAssign(new PbName(top.Mark), new PbName(top.Top))).ToList();
        var locals = tops.Select(top => new PbVariable(top.Mark, new("LONG"))).ToList();
        if (head.FirstOrDefault() is PbLocal declared)
          head[0] = declared with { Variables = [.. declared.Variables, .. locals] };
        else
          head.Insert(0, new PbLocal(locals));
        var rest = Exits(body.Skip(region.At).ToList());
        var ends = rest.Count > 0 && rest[^1] is PbExit { Kind: "SUB" or "FUNCTION" };
        result.Add(procedure with { Body = [.. head, .. marks, .. rest, .. ends ? [] : Rollback()] });
        this.RegionReport.Add($"region: {region.Function} released {string.Join(", ", tops.Select(top => top.Top))}");
      }

      return result;
    }

    /// <summary>
    /// The procedures that release from a mark on: for a pool, each record's members set to 0 and each
    /// of its strings emptied, then the top set back, so the allocator hands out a zeroed record again;
    /// for a store of strings, each string emptied, then the top set back.
    /// </summary>
    private IEnumerable<PbProcedure> ReleaseProcedures() {
      foreach (var pool in this._poolList) {
        if (!this._releases.TryGetValue(pool.Store, out var release))
          continue;
        var top = new PbName(pool.Top);
        var clear = pool.Members.Select(member => (PbStatement)new PbAssign(new PbMember(new PbCall(new PbName(pool.Store), [top]), member.Name), new PbInteger(0)))
          .Concat(pool.Fields.Values.Where(field => field.IsString).Select(field => (PbStatement)new PbAssign(new PbCall(new PbName(field.Name), [top]), new PbString(""))));
        yield return new PbProcedure(release, [new(true, "m", new("LONG"))], null, [
          new PbDoLoop(new(false, new PbBinary(top, ">", new PbName("m"))), null, [.. clear, new PbAssign(top, new PbBinary(top, "-", new PbInteger(1)))])
        ]) { IsHelper = true };
      }

      foreach (var store in this._stores.Values) {
        if (!this._releases.TryGetValue(store.Names["{A}"], out var release))
          continue;
        var top = new PbName(store.Names["{Top}"]);
        yield return new PbProcedure(release, [new(true, "m", new("LONG"))], null, [
          new PbDoLoop(new(false, new PbBinary(top, ">", new PbName("m"))), null, [
            new PbAssign(top, new PbBinary(top, "-", new PbInteger(1))),
            new PbAssign(new PbCall(new PbName(store.Names["{A}"]), [top]), new PbString(""))
          ])
        ]) { IsHelper = true };
      }
    }

  }

}
