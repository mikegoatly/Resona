using System.Reactive.Linq;
using System.Reactive.Subjects;

namespace Resona.Services.OS
{
    /// <summary>
    /// The user's choice of screen brightness. This only holds the choice; the head applies it to the real screen, on
    /// platforms where <see cref="ResonaOptions.SupportsManualScreenBrightness"/> is set.
    /// </summary>
    public interface IScreenBrightness
    {
        /// <summary>
        /// The brightness chosen by the user, or null to leave brightness to the system. Values are limited to
        /// between <see cref="ScreenBrightness.Minimum"/> and 1.
        /// </summary>
        double? Manual { get; set; }

        /// <summary>Emits the current value on subscription, then every change.</summary>
        IObservable<double?> ManualChanged { get; }
    }

    public sealed class ScreenBrightness : IScreenBrightness
    {
        /// <summary>Low enough for a dark bedroom, but never so dark that the slider can't be found again.</summary>
        public const double Minimum = 0.05D;

        private readonly BehaviorSubject<double?> manual = new(null);

        public double? Manual
        {
            get => this.manual.Value;
            set => this.manual.OnNext(value is { } brightness ? Math.Clamp(brightness, Minimum, 1D) : null);
        }

        public IObservable<double?> ManualChanged => this.manual.DistinctUntilChanged();
    }
}
