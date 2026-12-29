namespace Notepads.Views.MainPage
{
    using System;
    using System.Diagnostics;
    using Windows.Devices.Input;
    using Windows.UI;
    using Windows.UI.Xaml;
    using Windows.UI.Xaml.Controls;
    using Windows.UI.Xaml.Input;
    using Windows.UI.Xaml.Media;
    using Windows.UI.Xaml.Media.Animation;
    using Windows.UI.Xaml.Media.Imaging;

    public sealed partial class NotepadsMainPage
    {
        private readonly PetBehavior _pet = new PetBehavior();
        private readonly Stopwatch _petClock = Stopwatch.StartNew();
        private readonly DispatcherTimer _sleepTimer = new DispatcherTimer();
        private readonly Storyboard _sleepAnimation = new Storyboard();
        private bool _sleeping;

        private void InitializePet()
        {
            AddSleepLetter(SleepFirst, 0, 6, 10, 30);
            AddSleepLetter(SleepSecond, 1, -7, -10, 32);
            AddSleepLetter(SleepThird, 2, 5, 16, 35);

            _sleepTimer.Tick += (sender, args) =>
            {
                _sleepTimer.Stop();
                if (PetCanvas.Visibility == Visibility.Visible && PetCanvas.IsLoaded)
                    SchedulePetSleep();
            };

            // The text editor may already have handled this event. Leave input untouched.
            RootGrid.AddHandler(PointerMovedEvent, new PointerEventHandler(PetPointerMoved), true);
            RootGrid.PointerExited += (sender, args) =>
            {
                if (args.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;
                _pet.CenterEyes();
                UpdatePupils();
            };
            PetCanvas.Loaded += (sender, args) => RestartPet();
            PetCanvas.Unloaded += (sender, args) => StopPet();
            UpdatePet();
        }

        private void ShowPet(string name)
        {
            StopPet();
            if (name == "None")
            {
                PetCanvas.Visibility = Visibility.Collapsed;
                EditorPetImage.Source = null;
                return;
            }

            bool tabby = name == "Tabby";
            PetEyeMask.Fill = new SolidColorBrush(tabby
                ? Color.FromArgb(255, 236, 209, 166) : Color.FromArgb(255, 56, 55, 71));
            Irises.Fill = new SolidColorBrush(tabby
                ? Color.FromArgb(255, 145, 199, 126) : Color.FromArgb(255, 255, 226, 150));
            ClosedEyes.Fill = new SolidColorBrush(tabby
                ? Color.FromArgb(255, 65, 51, 57) : Color.FromArgb(255, 133, 129, 151));
            EditorPetImage.Source = new BitmapImage(new Uri($"ms-appx:///Assets/Pets/{name}.png"));
            PetCanvas.Visibility = Visibility.Visible;
            if (PetCanvas.IsLoaded) RestartPet();
        }

        private void StopPet()
        {
            _sleepTimer.Stop();
            SetSleeping(false);
        }

        private void RestartPet()
        {
            if (PetCanvas.Visibility != Visibility.Visible) return;
            _pet.Reset(_petClock.ElapsedMilliseconds);
            UpdatePupils();
            SchedulePetSleep();
        }

        private void PetPointerMoved(object sender, PointerRoutedEventArgs args)
        {
            if (PetCanvas.Visibility != Visibility.Visible ||
                args.Pointer.PointerDeviceType != PointerDeviceType.Mouse) return;

            var point = args.GetCurrentPoint(PetCanvas).Position;
            if (!_pet.Move(point.X, point.Y, _petClock.ElapsedMilliseconds)) return;
            UpdatePupils();
            if (!_sleeping) return;
            SetSleeping(false);
            SchedulePetSleep();
        }

        private void UpdatePupils()
        {
            // Keep the pupils within the smaller opening, including diagonal looks.
            double x = _pet.LookX * 0.75;
            double y = _pet.LookY * 0.5;
            if (PupilOffset.X != x) PupilOffset.X = x;
            if (PupilOffset.Y != y) PupilOffset.Y = y;
        }

        private void SchedulePetSleep()
        {
            // Recheck the deadline only when the timer fires instead of restarting it on every pixel.
            long remaining = _pet.Remaining(_petClock.ElapsedMilliseconds);
            if (remaining == 0)
            {
                SetSleeping(true);
                return;
            }
            _sleepTimer.Interval = TimeSpan.FromMilliseconds(remaining);
            _sleepTimer.Start();
        }

        private void AddSleepLetter(TextBlock letter, int index, double sway, double drift, double rise)
        {
            var transform = new CompositeTransform();
            letter.RenderTransform = transform;
            // Each track repeats independently. The initial delay runs just once, so
            // the next small z rises while the last large Z is still fading out.
            const double spacing = 1.1;
            const double cycle = 3 * spacing;
            void Animate(DependencyObject target, string property, params (double time, double value)[] frames)
            {
                var track = new DoubleAnimationUsingKeyFrames
                {
                    BeginTime = TimeSpan.FromSeconds(index * spacing),
                    Duration = new Duration(TimeSpan.FromSeconds(cycle)),
                    RepeatBehavior = RepeatBehavior.Forever
                };
                foreach (var frame in frames)
                {
                    track.KeyFrames.Add(new LinearDoubleKeyFrame
                    {
                        KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(frame.time)),
                        Value = frame.value
                    });
                }
                Storyboard.SetTarget(track, target);
                Storyboard.SetTargetProperty(track, property);
                _sleepAnimation.Children.Add(track);
            }

            Animate(letter, "Opacity", (0, 0), (0.45, 0.72), (2.1, 0.65), (cycle, 0));
            Animate(transform, "TranslateY", (0, 0), (cycle, -rise));
            Animate(transform, "TranslateX", (0, 0), (0.8, sway), (1.2, sway * 1.1),
                (2, sway * 0.55), (2.3, sway * 0.6), (cycle, drift));
            Animate(transform, "Rotation", (0, -sway), (1.5, sway), (cycle, -sway));
            Animate(transform, "ScaleX", (0, 0.7), (cycle, 1.15));
            Animate(transform, "ScaleY", (0, 0.7), (cycle, 1.15));
        }

        private void SetSleeping(bool sleeping)
        {
            if (_sleeping == sleeping) return;
            _sleeping = sleeping;
            OpenEyes.Visibility = sleeping ? Visibility.Collapsed : Visibility.Visible;
            ClosedEyes.Visibility = sleeping ? Visibility.Visible : Visibility.Collapsed;
            if (sleeping) _sleepAnimation.Begin();
            else _sleepAnimation.Stop();
        }
    }
}
