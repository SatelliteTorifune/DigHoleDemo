namespace Assets.Scripts
{
    using ModApi.Common;
    using ModApi.Settings.Core;
    /// <summary>
    /// The settings for the mod. These appear in the game's "Mod Settings" page automatically.
    /// </summary>
    /// <seealso cref="ModApi.Settings.Core.SettingsCategory{Assets.Scripts.ModSettings}" />
    public class ModSettings : SettingsCategory<ModSettings>
    {
        /// <summary>
        /// The mod settings instance.
        /// </summary>
        private static ModSettings _instance;

        /// <summary>
        /// Initializes a new instance of the <see cref="ModSettings"/> class.
        /// </summary>
        public ModSettings() : base("DigDemo")
        {
        }

        /// <summary>
        /// Gets the mod settings instance.
        /// </summary>
        /// <value>The mod settings instance.</value>
        public static ModSettings Instance => _instance ?? (_instance = Game.Instance.Settings.ModSettings.GetCategory<ModSettings>());

        /// <summary>
        /// Gets the radius used by the "Dig (custom)" UI button / console command, in meters.
        /// </summary>
        public NumericSetting<float> DigRadius { get; private set; }

        /// <summary>
        /// Gets the depth used by the "Dig (custom)" UI button / console command, in meters.
        /// </summary>
        public NumericSetting<float> DigDepth { get; private set; }

        /// <summary>
        /// Gets whether digs are allowed to go below sea level (which produces water-filled holes on
        /// planets with oceans). When false, the pit floor is kept just above sea level so shallow
        /// digs stay dry.
        /// </summary>
        public BoolSetting AllowUnderwaterDigs { get; private set; }

        /// <summary>
        /// Initializes the settings in the category.
        /// </summary>
        protected override void InitializeSettings()
        {
            // Locale keys in "{...}" are resolved by the settings UI at render time; the explicit
            // xmlName keeps the persisted setting key stable when the language changes.
            this.DigRadius = this.CreateNumeric<float>(
                    "{DigDemo.Settings.Radius}",
                    10f, 1500f, 10f, "digRadius")
                .SetDescription("{DigDemo.Settings.Radius.Description}")
                .SetDisplayFormatter(x => x.ToString("F0"))
                .SetDefault(120f);

            this.DigDepth = this.CreateNumeric<float>(
                    "{DigDemo.Settings.Depth}",
                    1f, 500f, 1f, "digDepth")
                .SetDescription("{DigDemo.Settings.Depth.Description}")
                .SetDisplayFormatter(x => x.ToString("F0"))
                .SetDefault(60f);

            this.AllowUnderwaterDigs = this.CreateBool(
                    "{DigDemo.Settings.AllowUnderwater}",
                    "allowUnderwaterDigs")
                .SetDescription("{DigDemo.Settings.AllowUnderwater.Description}")
                .SetDefault(false);
        }
    }
}

