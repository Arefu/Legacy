namespace Dragon_Radar
{
    internal static class Program
    {
        /// <summary>
        ///  The main entry point for the application. "Dragon Radar.exe [rom.gba]" opens that ROM straight away.
        /// </summary>
        [STAThread]
        static void Main(string[] args)
        {
            // To customize application configuration such as set high DPI settings or default font,
            // see https://aka.ms/applicationconfiguration.
            ApplicationConfiguration.Initialize();
            var form = new DragonRadarUI();
            if (args.Length > 0 && File.Exists(args[0])) form.Shown += (_, _) => form.OpenRom(args[0]);
            Application.Run(form);
        }
    }
}
