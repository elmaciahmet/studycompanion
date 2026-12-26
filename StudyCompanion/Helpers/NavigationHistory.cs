using System;
using System.Collections.Generic;

namespace StudyCompanion.Helpers
{
    public sealed class NavigationHistory
    {
        private readonly Stack<string> _backStack = new();
        private readonly Stack<string> _forwardStack = new();

        public string Current { get; private set; } = NavKeys.Heute;
        public bool CanGoBack => _backStack.Count > 0;
        public bool CanGoForward => _forwardStack.Count > 0;

        public void NavigateTo(string section)
        {
            if (string.IsNullOrWhiteSpace(section) ||
                string.Equals(section, Current, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            _backStack.Push(Current);
            Current = section;
            _forwardStack.Clear();
        }

        public bool TryGoBack(out string section)
        {
            if (_backStack.Count == 0)
            {
                section = Current;
                return false;
            }

            _forwardStack.Push(Current);
            Current = _backStack.Pop();
            section = Current;
            return true;
        }

        public bool TryGoForward(out string section)
        {
            if (_forwardStack.Count == 0)
            {
                section = Current;
                return false;
            }

            _backStack.Push(Current);
            Current = _forwardStack.Pop();
            section = Current;
            return true;
        }

        public void Reset(string initial = NavKeys.Heute)
        {
            _backStack.Clear();
            _forwardStack.Clear();
            Current = string.IsNullOrWhiteSpace(initial) ? NavKeys.Heute : initial;
        }
    }
}

