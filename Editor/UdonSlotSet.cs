using System;
using System.Collections;
using System.Collections.Generic;

namespace BetterUdon.Editor
{
    /// <summary>
    /// A set of small numbers, stored as bits in pages. A page only exists when it holds a number, so many sets
    /// with a few numbers each stay small.
    /// </summary>
    internal sealed class SlotSet : IEnumerable<int>
    {
        private const int WordsPerPage = 8;
        private const int BitsPerPage = WordsPerPage * 64;

        private ulong[][] _pages = Array.Empty<ulong[]>();

        public int Count
        {
            get
            {
                int count = 0;

                foreach (ulong[] page in _pages)
                {
                    if (page == null)
                        continue;

                    foreach (ulong word in page)
                        count += CountBits(word);
                }

                return count;
            }
        }

        public bool Contains(int number)
        {
            int page = number / BitsPerPage;
            return page < _pages.Length && _pages[page] != null &&
                   (_pages[page][number % BitsPerPage / 64] & (1UL << (number % 64))) != 0;
        }

        /// <summary>Returns false when the number was already there.</summary>
        public bool Add(int number)
        {
            ref ulong word = ref GetPage(number / BitsPerPage)[number % BitsPerPage / 64];
            ulong bit = 1UL << (number % 64);

            if ((word & bit) != 0)
                return false;

            word |= bit;
            return true;
        }

        /// <summary>Returns false when the number was not there.</summary>
        public bool Remove(int number)
        {
            if (!Contains(number))
                return false;

            _pages[number / BitsPerPage][number % BitsPerPage / 64] &= ~(1UL << (number % 64));
            return true;
        }

        /// <summary>Adds all numbers of another set that are not in the third. Returns how many are new.</summary>
        public int UnionWith(SlotSet other, SlotSet except = null)
        {
            int added = 0;

            for (int i = 0; i < other._pages.Length; i++)
            {
                ulong[] source = other._pages[i];

                if (source == null)
                    continue;

                ulong[] excluded = except != null && i < except._pages.Length ? except._pages[i] : null;
                ulong[] target = i < _pages.Length ? _pages[i] : null;

                for (int w = 0; w < WordsPerPage; w++)
                {
                    ulong word = source[w];

                    if (excluded != null)
                        word &= ~excluded[w];

                    if (target != null)
                        word &= ~target[w];

                    if (word == 0)
                        continue;

                    target ??= GetPage(i);
                    target[w] |= word;
                    added += CountBits(word);
                }
            }

            return added;
        }

        public SlotSet Clone()
        {
            SlotSet clone = new SlotSet { _pages = new ulong[_pages.Length][] };

            for (int i = 0; i < _pages.Length; i++)
                clone._pages[i] = (ulong[])_pages[i]?.Clone();

            return clone;
        }

        /// <summary>The numbers in ascending order.</summary>
        public IEnumerator<int> GetEnumerator()
        {
            for (int i = 0; i < _pages.Length; i++)
            {
                if (_pages[i] == null)
                    continue;

                for (int w = 0; w < WordsPerPage; w++)
                {
                    // Bits below the lowest one that is set give its position.
                    for (ulong word = _pages[i][w]; word != 0; word &= word - 1)
                        yield return i * BitsPerPage + w * 64 + CountBits((word & (~word + 1)) - 1);
                }
            }
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private ulong[] GetPage(int index)
        {
            if (index >= _pages.Length)
                Array.Resize(ref _pages, index + 1);

            return _pages[index] ??= new ulong[WordsPerPage];
        }

        private static int CountBits(ulong word)
        {
            word -= (word >> 1) & 0x5555555555555555UL;
            word = (word & 0x3333333333333333UL) + ((word >> 2) & 0x3333333333333333UL);
            word = (word + (word >> 4)) & 0x0F0F0F0F0F0F0F0FUL;
            return (int)((word * 0x0101010101010101UL) >> 56);
        }
    }
}
