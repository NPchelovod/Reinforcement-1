using System;
using System.Windows;

namespace Reinforcement.Heat
{
    internal static class Standalone
    {
        [STAThread]
        public static void Main()
        {
            new Application().Run(new HeatWindow());
        }
    }
}
