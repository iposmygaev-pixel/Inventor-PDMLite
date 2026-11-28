using PdmLite.Index.Operations;

namespace PdmLite.Library.Tests;

/// <summary>Смена только регистра букв в имени: через временное имя, при сбое — возврат прежнего имени.</summary>
public sealed class CaseOnlyRenameTests
{
    private sealed class FakeMoves(int failAt, int failBackAt = -1)
    {
        public List<(string From, string To)> Done { get; } = [];
        private int _call;

        public void Move(string from, string to)
        {
            _call++;
            if (_call == failAt || _call == failBackAt) throw new IOException($"занято (шаг {_call})");
            Done.Add((from, to));
        }
    }

    [Fact]
    public void Success_GoesThroughTemporaryName()
    {
        var moves = new FakeMoves(failAt: 0);
        ProjectFileOperations.RenameCaseOnly("деталь.ipt", "Деталь.ipt", moves.Move);
        Assert.Equal(2, moves.Done.Count);
        Assert.StartsWith("деталь.ipt.pdmlite-rename-", moves.Done[0].To);
        Assert.Equal((moves.Done[0].To, "Деталь.ipt"), moves.Done[1]);
    }

    [Fact]
    public void SecondStepFails_OriginalNameIsRestored()
    {
        var moves = new FakeMoves(failAt: 2);
        var error = Assert.Throws<IOException>(() => ProjectFileOperations.RenameCaseOnly("деталь.ipt", "Деталь.ipt", moves.Move));
        Assert.Contains("шаг 2", error.Message);
        Assert.Equal((moves.Done[0].To, "деталь.ipt"), moves.Done[^1]);
    }

    [Fact]
    public void RestoreAlsoFails_ErrorNamesTemporaryFile()
    {
        var moves = new FakeMoves(failAt: 2, failBackAt: 3);
        var error = Assert.Throws<IOException>(() => ProjectFileOperations.RenameCaseOnly("деталь.ipt", "Деталь.ipt", moves.Move));
        Assert.Contains(moves.Done[0].To, error.Message);
    }

    [Fact]
    public void FirstStepFails_NothingIsMoved()
    {
        var moves = new FakeMoves(failAt: 1);
        Assert.Throws<IOException>(() => ProjectFileOperations.RenameCaseOnly("деталь.ipt", "Деталь.ipt", moves.Move));
        Assert.Empty(moves.Done);
    }
}
