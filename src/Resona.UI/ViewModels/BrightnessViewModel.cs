using System;
using System.Reactive.Linq;

using ReactiveUI.Reactive;

using Resona.Services;
using Resona.Services.OS;

namespace Resona.UI.ViewModels
{
    public class BrightnessViewModel : ReactiveObject
    {
        private readonly IScreenBrightness screenBrightness;

#if DEBUG
        public BrightnessViewModel()
            : this(new ScreenBrightness(), new ResonaOptions { SupportsManualScreenBrightness = true })
        {
        }
#endif

        public BrightnessViewModel(IScreenBrightness screenBrightness, ResonaOptions options)
        {
            this.screenBrightness = screenBrightness;
            this.IsSupported = options.SupportsManualScreenBrightness;

            this.screenBrightness.ManualChanged
                .ObserveOn(RxSchedulers.MainThreadScheduler)
                .Subscribe(_ =>
                {
                    this.RaisePropertyChanged(nameof(this.Brightness));
                    this.RaisePropertyChanged(nameof(this.IsAutomatic));
                });
        }

        /// <summary>Whether to offer the control at all.</summary>
        public bool IsSupported { get; }

        /// <summary>The slider position. Moving it switches to manual brightness; it rests at full while automatic.</summary>
        public double Brightness
        {
            get => this.screenBrightness.Manual ?? 1D;
            set
            {
                if (this.Brightness != value)
                {
                    this.screenBrightness.Manual = value;
                }
            }
        }

        /// <summary>Whether the system controls brightness. Turning it off holds the slider's brightness.</summary>
        public bool IsAutomatic
        {
            get => this.screenBrightness.Manual is null;
            set
            {
                if (this.IsAutomatic != value)
                {
                    this.screenBrightness.Manual = value ? null : this.Brightness;
                }
            }
        }
    }
}
