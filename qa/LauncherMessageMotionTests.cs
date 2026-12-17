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

            var messages = new ManagerMod.LauncherMessageHistory();
            string[] labels = ManagerMod.ActivityLabels("Checking");
            Check(labels[0] == "Checking.<color=#00000000>..</color>" &&
                labels[1] == "Checking..<color=#00000000>.</color>" && labels[2] == "Checking...",
                "All activity variants reserve three dot glyphs without showing all three.");
            messages.ObserveActivity(labels, 20);
            messages.ObserveActivity(labels, 26);
            Check(messages.ActiveIndex == 0 && messages.IsVisible(0, 26) && messages.Rows[1].Message == null,
                "Long-running work has one visible white row without repeated insertion.");
            messages.Publish(new("Completed.", ManagerMod.MessageKind.Success, 26.01));
            messages.ObserveActivity(null, 26.01);
            Check(messages.Rows[0].Kind == ManagerMod.MessageKind.Success && messages.Rows[1].Activity == labels &&
                messages.ActiveIndex == -1 && messages.IsVisible(1, 26.01 + duration),
                "A successful result keeps the white start as the previous row.");
            Check(!messages.IsVisible(1, 30.02), "The previous start fades four seconds after inactivity.");

            messages.Clear();
            messages.ObserveActivity(labels, 40);
            messages.Publish(new("Failed.", ManagerMod.MessageKind.Error, 40));
            messages.ObserveActivity(null, 40);
            messages.ObserveActivity(labels, 40);
            messages.Publish(new("Try again.", ManagerMod.MessageKind.Warning, 40));
            messages.ObserveActivity(null, 40);
            Check(messages.Rows[0].Kind == ManagerMod.MessageKind.Warning && messages.Rows[1].Activity == labels &&
                messages.Rows[2].Kind == ManagerMod.MessageKind.Error && messages.Rows[3].Activity == labels,
                "Starts, errors and warnings from the same frame retain publication order and style.");
            messages.Motion.InsertRows(row * 4, row * 4, 40);
            Check(row * 2, messages.Motion.Position(40 + duration / 2), "Mixed same-frame messages share the eased displacement.");
            Check(0, messages.Motion.Position(40 + duration), "Mixed messages settle together after 450 ms.");
            messages.Clear();
            Check(messages.ActiveIndex == -1 && !messages.IsVisible(0, 40), "Leaving the menu clears the history and active row.");
            Console.WriteLine("17 launcher message transition checks passed.");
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

    private static void Check(bool condition, string description)
    {
        if (!condition) throw new Exception(description);
    }
}
