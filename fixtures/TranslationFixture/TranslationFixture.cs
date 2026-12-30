namespace DeepSpaceTranslation.Fixture
{
    public sealed class TranslationFixture : IMod
    {
        public void Init(ModManifest manifest)
        {
            string modId = manifest.ID;
            ModConfig config = ModHelper.GetConfig(modId);

            config.Define("widget_name", false, "文本样例", () => ModHelper.GetLocalized(modId, "widget_name"));
            config.Define("widget_description", false, "文本样例", () => ModHelper.GetLocalized(modId, "widget_description", 7));
            config.Define("existing", false, "文本样例", () => ModHelper.GetLocalized(modId, "existing"));
            config.Define("spare_parts", false, "文本样例", () => ModHelper.GetLocalized(modId, "spare_parts", 2));
        }

        public void OnEnable()
        {
        }

        public void OnDisable()
        {
        }
    }
}
