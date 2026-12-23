using System;

namespace FartApp
{
    // The GREATEST fart simulator ever built. Tremendous engineering. Nobody does it better.
    class Program
    {
        static void Main(string[] args)
        {
            Console.WriteLine("Brace yourselves, folks. This is going to be BIG. Maybe the biggest.");
            Console.WriteLine("Tremendous sound. Nobody has heard a fart like this before. Believe me.");

            var rnd = new Random();
            int blasts = rnd.Next(8, 14); // a real big, beautiful one

            for (int i = 0; i < blasts; i++)
            {
                // Low, sloppy frequencies = that classic raspberry effect.
                // Console.Beep is Windows-only, which, frankly, is the best platform anyway.
                int frequency = rnd.Next(60, 180);   // low and rumbly
                int duration = rnd.Next(40, 160);    // short, choppy bursts

                Console.Beep(frequency, duration);

                // tiny random gaps between bursts, very natural, very authentic
                System.Threading.Thread.Sleep(rnd.Next(5, 30));
            }

            Console.WriteLine();
            Console.WriteLine("And THAT, ladies and gentlemen, is what WINNING sounds like.");
            Console.WriteLine("Some people call it crude. I call it an absolute masterpiece. Huge, honestly.");
        }
    }
}
