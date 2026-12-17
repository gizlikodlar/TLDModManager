using System;
using TldModManager;

internal static class LauncherMessageMotionTests
{
    private static int Main()
    {
        try
        {
            const float row = 26;
            double duration = LauncherMessageMotion.Duration;
            LauncherMessageMotion history = default;
            history.InsertRows(row, row, 10);
            Check(row, history.Position(10), "A completion starts one row below its destination.");
            Check(21.9375f, history.Position(10 + duration / 4), "The first quarter eases in.");
            Check(row / 2, history.Position(10 + duration / 2), "The midpoint is half a row.");
            Check(0, history.Position(11), "A completion settles after 450 ms.");

            history.InsertRows(row, row * 2, 12);
            double second = 12.12;
            float prior = history.Position(second);
            history.InsertRows(44, row * 2 + 44, second);
            Check(prior, history.Position(second) - 44, "A wrapped completion preserves every prior row position when inserted.");
            double third = 12.21;
            prior = history.Position(third);
            history.InsertRows(row, row * 3 + 44, third);
            Check(prior, history.Position(third) - row, "A third rapid completion rebases the same animation.");
            Check(0, history.Position(third + duration), "A rapid sequence settles on the final slots.");

            for (int i = 0; i < 10; i++) history.InsertRows(row, row * 5, 15);
            Check(row * 5, history.Position(15), "A same-frame burst is bounded by the existing history height.");
            Check(0, history.Position(16), "The bounded burst settles without a queue of animations.");

            LauncherMessageMotion activity = default;
            activity.MoveTo(row, 20);
            float reserved = activity.Position(20.2);
            activity.MoveTo(row, 20.2);
            Check(row, activity.Position(20 + duration), "Repeated busy redraws do not restart the transition.");
            activity = default;
            activity.MoveTo(row, 20);
            activity.MoveTo(0, 20.2);
            Check(reserved, activity.Position(20.2), "Finishing an operation reverses the reservation from its current position.");
            Check(0, activity.Position(20.2 + duration), "The activity slot closes smoothly.");
            Console.WriteLine("12 launcher message transition checks passed.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void Check(float expected, float actual, string description)
    {
        if (Math.Abs(expected - actual) > .001f)
            throw new Exception($"{description} Expected {expected}, got {actual}.");
    }
}
