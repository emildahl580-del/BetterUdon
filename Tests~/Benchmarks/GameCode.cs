using System.Collections.Generic;
using System.Linq;
using BetterUdon;
using UnityEngine;

// Code as it is written in worlds, for `dotnet run --project Tests~ -- --benchmark`. Results are compared with C#,
// so every benchmark logs one. Warm-up and setup are part of the count, so the loops are long enough to outweigh them.

/// <summary>What an Update method usually does: read inputs, move a value, clamp it, compare with a timer.</summary>
public class BenchUpdate : BetterUdonBehaviour
{
    public float speed = 2.5f;
    public float limit = 40f;
    private float _position;
    private float _cooldown = 1f;
    private int _shots;
    private bool _forward = true;

    public void BenchDoorAndTimer()
    {
        for (int frame = 0; frame < 200; frame++)
            Step(0.02f);

        Debug.Log(_position + " " + _shots);
    }

    private void Step(float deltaTime)
    {
        if (_forward)
            _position += speed * deltaTime;
        else
            _position -= speed * deltaTime;

        if (_position > limit || _position < 0f)
            _forward = !_forward;

        _cooldown -= deltaTime;

        if (_cooldown <= 0f)
        {
            _cooldown = 1f;
            _shots++;
        }
    }
}

public class BenchVectors : BetterUdonBehaviour
{
    public void BenchProjectiles()
    {
        Vector3[] positions = new Vector3[10];
        Vector3[] velocities = new Vector3[10];

        for (int i = 0; i < positions.Length; i++)
            velocities[i] = new Vector3(i, 5f, 1f);

        for (int frame = 0; frame < 20; frame++)
        {
            for (int i = 0; i < positions.Length; i++)
            {
                velocities[i].y -= 9.81f * 0.02f;
                positions[i] += velocities[i] * 0.02f;

                if (positions[i].y < 0f)
                {
                    Vector3 position = positions[i];
                    position.y = 0f;
                    positions[i] = position;
                }
            }
        }

        Debug.Log(positions[9].ToString());
    }
}

public class BenchArrays : BetterUdonBehaviour
{
    public void BenchGameOfLife()
    {
        const int size = 12;
        bool[] cells = new bool[size * size];
        bool[] next = new bool[size * size];
        cells[14] = cells[27] = cells[37] = cells[38] = cells[39] = true;

        for (int generation = 0; generation < 3; generation++)
        {
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    int count = 0;

                    for (int dy = -1; dy <= 1; dy++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0)
                                continue;

                            int nx = (x + dx + size) % size;
                            int ny = (y + dy + size) % size;

                            if (cells[ny * size + nx])
                                count++;
                        }
                    }

                    next[y * size + x] = count == 3 || (count == 2 && cells[y * size + x]);
                }
            }

            bool[] swap = cells;
            cells = next;
            next = swap;
        }

        int alive = 0;
        foreach (bool cell in cells)
        {
            if (cell)
                alive++;
        }

        Debug.Log(alive);
    }

    public void BenchSortScores()
    {
        int[] scores = new int[40];
        for (int i = 0; i < scores.Length; i++)
            scores[i] = i * 7919 % 101;

        for (int i = 1; i < scores.Length; i++)
        {
            int value = scores[i];
            int j = i - 1;

            while (j >= 0 && scores[j] < value)
            {
                scores[j + 1] = scores[j];
                j--;
            }

            scores[j + 1] = value;
        }

        Debug.Log(scores[0] + " " + scores[20] + " " + scores[39]);
    }
}

public class BenchCollections : BetterUdonBehaviour
{
    private readonly List<int> _numbers = new List<int>();
    private readonly Dictionary<string, int> _scores = new Dictionary<string, int>();

    public void BenchListAddAndSum()
    {
        for (int i = 0; i < 200; i++)
            _numbers.Add(i);

        int sum = 0;
        for (int i = 0; i < _numbers.Count; i++)
            sum += _numbers[i];

        foreach (int number in _numbers)
            sum += number;

        Debug.Log(sum);
    }

    public void BenchListRemove()
    {
        for (int i = 0; i < 60; i++)
            _numbers.Add(i);

        while (_numbers.Count > 10)
            _numbers.RemoveAt(0);

        for (int i = 10; i < 60; i += 2)
            _numbers.Remove(i);

        Debug.Log(_numbers.Count + " " + _numbers.Contains(51));
    }

    public void BenchDictionaryScores()
    {
        string[] names = { "ann", "bob", "cat", "dan", "eve", "fay", "gus", "hal", "ivy", "jon", "kim", "lee" };

        for (int round = 0; round < 10; round++)
        {
            foreach (string player in names)
            {
                if (_scores.ContainsKey(player))
                    _scores[player] += round;
                else
                    _scores[player] = 1;
            }
        }

        int total = 0;
        foreach (KeyValuePair<string, int> pair in _scores)
            total += pair.Value;

        if (_scores.TryGetValue("lee", out int lee))
            total += lee;

        Debug.Log(total);
    }

    public void BenchQueue()
    {
        Queue<int> queue = new Queue<int>();
        int sum = 0;

        for (int i = 0; i < 100; i++)
        {
            queue.Enqueue(i);

            if (queue.Count > 8)
                sum += queue.Dequeue();
        }

        Debug.Log(sum);
    }

    public void BenchLinq()
    {
        for (int i = 0; i < 100; i++)
            _numbers.Add(i);

        Debug.Log(_numbers.Where(n => n % 3 == 0).Select(n => n * 2).Sum() + " " + _numbers.Count(n => n > 50) + " " + _numbers.Any(n => n == 70));
    }
}

public class BenchStructs : BetterUdonBehaviour
{
    private struct Item
    {
        public int Id;
        public int Count;
        public float Weight;

        public Item(int id, int count, float weight)
        {
            Id = id;
            Count = count;
            Weight = weight;
        }

        public float Total => Count * Weight;
    }

    private readonly Item[] _slots = new Item[20];

    public void BenchInventory()
    {
        for (int i = 0; i < _slots.Length; i++)
            _slots[i] = new Item(i, i % 4, 0.5f);

        float weight = 0f;

        for (int round = 0; round < 10; round++)
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                Item item = _slots[i];

                if (item.Count == 0)
                    continue;

                weight += item.Total;
                _slots[i].Count++;
            }
        }

        Debug.Log(weight);
    }
}

public class BenchClasses : BetterUdonBehaviour
{
    private abstract class Unit
    {
        public int Health = 100;
        public bool IsAlive => Health > 0;
        public abstract int Attack();
        public void Hurt(int damage) => Health = Mathf.Max(0, Health - damage);
    }

    private class Archer : Unit
    {
        private int _arrows = 5;
        public override int Attack() => _arrows-- > 0 ? 7 : 1;
    }

    private class Knight : Unit
    {
        public override int Attack() => IsAlive ? 5 : 0;
    }

    public void BenchBattle()
    {
        List<Unit> units = new List<Unit>();
        for (int i = 0; i < 10; i++)
            units.Add(i % 2 == 0 ? (Unit)new Archer() : new Knight());

        for (int round = 0; round < 10; round++)
        {
            for (int i = 0; i < units.Count; i++)
            {
                Unit target = units[(i + 3) % units.Count];

                if (target.IsAlive)
                    target.Hurt(units[i].Attack());
            }
        }

        int health = 0;
        foreach (Unit unit in units)
            health += unit.Health;

        Debug.Log(health);
    }
}

public class BenchMethods : BetterUdonBehaviour
{
    private enum State { Idle, Walking, Jumping, Falling }

    private State _state;
    private int _changes;

    public void BenchStateMachine()
    {
        for (int i = 0; i < 200; i++)
        {
            State next = Next(_state, i);

            if (next != _state)
            {
                _state = next;
                _changes++;
            }
        }

        Debug.Log(_changes + " " + (int)_state);
    }

    private State Next(State state, int tick)
    {
        switch (state)
        {
            case State.Idle: return tick % 3 == 0 ? State.Walking : State.Idle;
            case State.Walking: return tick % 5 == 0 ? State.Jumping : State.Walking;
            case State.Jumping: return State.Falling;
            default: return State.Idle;
        }
    }

    public void BenchRecursion() => Debug.Log(Fibonacci(12));

    private int Fibonacci(int n) => n < 2 ? n : Fibonacci(n - 1) + Fibonacci(n - 2);

    public void BenchText()
    {
        string board = "";

        for (int i = 0; i < 40; i++)
        {
            int minutes = i * 17 / 60;
            int seconds = i * 17 % 60;
            board = $"{i + 1}. {minutes:00}:{seconds:00}\n";
        }

        Debug.Log(board);
    }

    public void BenchDelegates()
    {
        System.Func<int, int> twice = x => x * 2;
        int sum = 0;

        for (int i = 0; i < 100; i++)
            sum += twice(i);

        Debug.Log(sum);
    }
}
