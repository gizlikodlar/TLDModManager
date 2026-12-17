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
            long check = messages.Start(labels, 20);
            Check(messages.Rows[0].Active && messages.IsVisible(0, 26) && messages.Rows[1].Message == null,
                "Long-running work has one visible white row.");
            messages.Finish(check, true, 26.01);
            Check(messages.Rows[0].Succeeded && !messages.Rows[0].Active && messages.Rows[0].Message == labels[^1] &&
                messages.Rows[1].Message == null && messages.IsVisible(0, 26.01 + duration),
                "A successful result marks the start in place without another row.");
            Check(!messages.IsVisible(0, 30.02), "The completed start fades after four seconds.");

            messages.Clear();
            long failed = messages.Start(labels, 40);
            long other = messages.Start(labels, 40);
            messages.Finish(failed, false, 40);
            messages.Publish(new("Failed.", ManagerMod.MessageKind.Error, 40));
            Check(messages.Rows[0].Kind == ManagerMod.MessageKind.Error && messages.Rows[1].Active &&
                messages.Rows[1].Id == other && !messages.Rows[2].Succeeded && !messages.Rows[2].Active,
                "A same-frame failure cannot end another operation with the same label.");
            string[] phase = ManagerMod.ActivityLabels("Verifying");
            messages.SetPhase(other, phase);
            Check(messages.Rows[1].Id == other && messages.Rows[1].Activity == phase && messages.Rows[3].Message == null,
                "Changing a phase keeps the operation's original row.");
            messages.Finish(other, true, 40);
            Check(messages.Rows[1].Succeeded && messages.Rows[1].Message == phase[^1] && messages.Rows[3].Message == null,
                "Completing a fast concurrent operation updates only its own row.");
            messages.Publish(new("Try again.", ManagerMod.MessageKind.Warning, 40));
            Check(messages.Rows[0].Kind == ManagerMod.MessageKind.Warning && messages.Rows[1].Kind == ManagerMod.MessageKind.Error,
                "Errors and warnings retain their own rows and publication order.");
            messages.Motion.InsertRows(row * 4, row * 4, 40);
            Check(row * 2, messages.Motion.Position(40 + duration / 2), "Mixed messages share the eased displacement.");
            Check(0, messages.Motion.Position(40 + duration), "Mixed messages settle together after 450 ms.");
            messages.Clear();
            long next = messages.Start(labels, 41);
            messages.Finish(other, true, 41);
            Check(messages.Rows[0].Id == next && messages.Rows[0].Active && !messages.Rows[0].Succeeded,
                "A late completion after leaving the menu cannot mark a new row.");
            long oldest = next;
            for (int i = 0; i < messages.Rows.Length; i++) messages.Start(labels, 42);
            messages.Finish(oldest, true, 42);
            Check(messages.Rows[0].Active && !messages.Rows[0].Succeeded,
                "A completion for an evicted row cannot mark another operation.");
            Console.WriteLine("21 launcher message transition checks passed.");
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
