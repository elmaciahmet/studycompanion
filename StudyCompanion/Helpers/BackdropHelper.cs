using System;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using WinRT;

namespace StudyCompanion.Helpers
{
    public sealed class BackdropHelper : IDisposable
    {
        private Window? _window;
        private FrameworkElement? _rootElement;
        private MicaController? _micaController;
        private SystemBackdropConfiguration? _configuration;

        public void Attach(Window window, FrameworkElement rootElement)
        {
            _window = window ?? throw new ArgumentNullException(nameof(window));
            _rootElement = rootElement ?? throw new ArgumentNullException(nameof(rootElement));

            if (MicaController.IsSupported())
            {
                _configuration = new SystemBackdropConfiguration
                {
                    IsInputActive = true,
                    Theme = MapTheme(rootElement.ActualTheme)
                };

                _micaController = new MicaController
                {
                    Kind = MicaKind.Base
                };

                _micaController.AddSystemBackdropTarget(window.As<ICompositionSupportsSystemBackdrop>());
                _micaController.SetSystemBackdropConfiguration(_configuration);

                window.Activated += OnWindowActivated;
                rootElement.ActualThemeChanged += OnRootThemeChanged;
            }
            else if (Application.Current?.Resources["FallbackRootGridStyle"] is Style fallbackStyle)
            {
                rootElement.Style = fallbackStyle;
            }

            TitleBarHelper.ApplySystemThemeToCaptionButtons(window, rootElement.ActualTheme);
        }

        public void UpdateTheme(ElementTheme actualTheme)
        {
            if (_configuration is not null)
            {
                _configuration.Theme = MapTheme(actualTheme);
            }

            if (_window is not null)
            {
                TitleBarHelper.ApplySystemThemeToCaptionButtons(_window, actualTheme);
            }
        }

        private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
        {
            if (_configuration is not null)
            {
                _configuration.IsInputActive = args.WindowActivationState != WindowActivationState.Deactivated;
            }
        }

        private void OnRootThemeChanged(FrameworkElement sender, object args)
        {
            UpdateTheme(sender.ActualTheme);
        }

        private static SystemBackdropTheme MapTheme(ElementTheme theme) => theme switch
        {
            ElementTheme.Dark => SystemBackdropTheme.Dark,
            ElementTheme.Light => SystemBackdropTheme.Light,
            _ => SystemBackdropTheme.Default
        };

        public void Dispose()
        {
            if (_window is not null)
            {
                _window.Activated -= OnWindowActivated;
                _window = null;
            }

            if (_rootElement is not null)
            {
                _rootElement.ActualThemeChanged -= OnRootThemeChanged;
                _rootElement = null;
            }

            _micaController?.Dispose();
            _micaController = null;
            _configuration = null;
        }
    }
}

