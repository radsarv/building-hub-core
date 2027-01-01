using BuildingHub.Domain.Common;

namespace BuildingHub.Domain.BankImport;

/// <summary>A place where the bank's balance changed without a movement that tells why (R-0013 FR-9).
/// <paramref name="Earlier"/> is null before the first movement, where <paramref name="Expected"/> is the balance the account
/// was added with.</summary>
public sealed record BankGap(BankMovement? Earlier, BankMovement Later, Money Expected)
{
    /// <summary>By how much the balance changed unexplained.</summary>
    public Money Change => Later.BalanceBefore - Expected;
}

/// <summary>
/// The movements of an account in the order in which each balance follows from the one before (R-0013 FR-9). The times alone do
/// not give it: messages have no seconds, and a bank may book the movements of a day in another order than they were made.
/// So days follow each other, and within a day the balances decide, and the times where the balances leave a choice.
/// </summary>
public sealed class BankChain
{
    private BankChain(IReadOnlyList<BankMovement> movements, IReadOnlyList<BankGap> gaps) => (Movements, Gaps) = (movements, gaps);

    public IReadOnlyList<BankMovement> Movements { get; }

    public IReadOnlyList<BankGap> Gaps { get; }

    /// <summary>Arranges different movements of one account. <paramref name="opening"/> is the balance before the
    /// first.</summary>
    public static BankChain Of(IEnumerable<(BankMovement Movement, int? Second)> movements, Money opening)
    {
        ArgumentNullException.ThrowIfNull(movements);
        var ordered = new List<BankMovement>();
        var gaps = new List<BankGap>();
        var balance = opening;
        foreach (var day in movements.GroupBy(m => m.Movement.Date).OrderBy(d => d.Key))
        {
            var left = new Day(day.OrderBy(m => m.Movement.Time).ThenBy(m => m.Second ?? 0).Select(m => m.Movement));
            while (left.Any)
            {
                var run = left.TakeRun(balance);
                if (run.Count == 0)
                {
                    var start = left.Start();
                    gaps.Add(new BankGap(ordered.Count > 0 ? ordered[^1] : null, start, balance));
                    run = left.TakeRun(start.BalanceBefore);
                }

                ordered.AddRange(run);
                balance = ordered[^1].Balance;
            }
        }

        return new BankChain(ordered, gaps);
    }

    /// <summary>The movements of one day that are not in the chain yet.</summary>
    private sealed class Day
    {
        private readonly List<BankMovement> _movements;
        private readonly bool[] _taken;
        private readonly Dictionary<Money, List<int>> _from = [];

        /// <summary>How many movements that are left end at each balance.</summary>
        private readonly Dictionary<Money, int> _endings = [];
        private int _left;

        public Day(IEnumerable<BankMovement> movements)
        {
            _movements = [.. movements];
            _taken = new bool[_movements.Count];
            _left = _movements.Count;
            for (var i = 0; i < _movements.Count; i++)
            {
                if (!_from.TryGetValue(_movements[i].BalanceBefore, out var same))
                {
                    _from.Add(_movements[i].BalanceBefore, same = []);
                }

                same.Add(i);
                _endings[_movements[i].Balance] = _endings.GetValueOrDefault(_movements[i].Balance) + 1;
            }
        }

        public bool Any => _left > 0;

        /// <summary>Where to go on after a gap: the earliest movement that follows from no other, or else the
        /// earliest.</summary>
        public BankMovement Start()
        {
            var left = Enumerable.Range(0, _movements.Count).Where(i => !_taken[i]).Select(i => _movements[i]).ToList();
            var free = left.FindIndex(m => _endings.GetValueOrDefault(m.BalanceBefore) == 0);
            return left[Math.Max(free, 0)];
        }

        /// <summary>Takes the movements that follow from <paramref name="balance"/> one after another. Where the balance was
        /// the same twice, the way first taken may leave out a detour that comes back to it, which is put in
        /// afterwards.</summary>
        public List<BankMovement> TakeRun(Money balance)
        {
            var run = Walk(balance);
            for (var i = 0; i < run.Count && Any; i++)
            {
                var at = _movements[run[i]].BalanceBefore;
                var detour = Walk(at);
                if (detour.Count > 0 && _movements[detour[^1]].Balance == at)
                {
                    run.InsertRange(i, detour);
                }
                else
                {
                    detour.ForEach(Release);
                }
            }

            return run.ConvertAll(i => _movements[i]);
        }

        private List<int> Walk(Money balance)
        {
            var walk = new List<int>();
            while (_from.TryGetValue(balance, out var next) && next.FindIndex(i => !_taken[i]) is >= 0 and var found)
            {
                var taken = next[found];
                _taken[taken] = true;
                _left--;
                balance = _movements[taken].Balance;
                _endings[balance]--;
                walk.Add(taken);
            }

            return walk;
        }

        private void Release(int index)
        {
            _taken[index] = false;
            _left++;
            _endings[_movements[index].Balance]++;
        }
    }
}
