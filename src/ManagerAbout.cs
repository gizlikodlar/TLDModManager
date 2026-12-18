using UnityEngine;

namespace TldModManager
{
    public sealed partial class ManagerMod
    {
        private const string AboutHeading = "Human Creativity Meets Artificial Intelligence";
        private const string AboutPhilosophy = "Innovation begins where the comfort of tradition ends. New tools do not diminish human creativity; they can amplify it, accelerate innovation, and turn imagination into reality. The refusal to explore them, however, may limit what we are capable of achieving.";
        private const string AboutMotto = "Driven by curiosity.\nGuided by human decisions.\nEmpowered by AI.";
        private const string AboutAffiliation = "An independent community project. Not affiliated with Hinterland Studio.";
        private const string AboutRepository = "https://github.com/gizlikodlar/TLDModManager";
        private static readonly string[] AboutParagraphs =
        {
            "TLD Mod Manager is an independent, AI-assisted software project created out of curiosity, a passion for gaming, and a desire to learn.",
            "Originally started as a personal educational project, it explores practical software engineering concepts, reverse engineering, game modding, software architecture, GitHub integration, network communication, dependency management, cybersecurity, and automated software distribution.",
            "Its purpose goes beyond simplifying mod management. It aims to demonstrate what can be achieved when human creativity, critical thinking, and problem-solving are combined with the capabilities of artificial intelligence.",
            "This project represents a journey of experimentation, learning, and continuous improvement, shared freely with the gaming community."
        };

        private string aboutVersionLabel;
        private GUIStyle aboutAuthorStyle, aboutPhilosophyStyle, aboutMottoStyle, aboutAffiliationStyle;
        private float measuredAboutWidth;
        private float aboutHeadingHeight, aboutPhilosophyHeight, aboutMottoHeight, aboutAffiliationHeight;
        private readonly float[] aboutParagraphHeights = new float[AboutParagraphs.Length];

        private void DrawAbout(Rect viewport)
        {
            const float inset = 22;
            const float headingTop = 151;
            const float paragraphGap = 16;
            float contentWidth = viewport.width - 18;
            float width = contentWidth - 2 * inset;
            var heading = wrappedSettingTitleStyle ??=
                new GUIStyle(LabelStyle(21, true, TextAnchor.UpperLeft)) { wordWrap = true };
            aboutAuthorStyle ??= new GUIStyle(LabelStyle(19, false, TextAnchor.MiddleCenter)) { richText = true };
            aboutPhilosophyStyle ??= new GUIStyle(NoteStyle()) { fontStyle = FontStyle.Italic };
            aboutMottoStyle ??= new GUIStyle(LabelStyle(18, false, TextAnchor.UpperCenter))
                { fontStyle = FontStyle.Italic, wordWrap = true };
            aboutAffiliationStyle ??= new GUIStyle(LabelStyle(16, false, TextAnchor.UpperCenter)) { wordWrap = true };
            if (measuredAboutWidth != width)
            {
                measuredAboutWidth = width;
                aboutHeadingHeight = NoteHeight(AboutHeading, width, heading);
                for (int index = 0; index < AboutParagraphs.Length; index++)
                    aboutParagraphHeights[index] = NoteHeight(AboutParagraphs[index], width);
                aboutPhilosophyHeight = NoteHeight(AboutPhilosophy, width, aboutPhilosophyStyle);
                aboutMottoHeight = NoteHeight(AboutMotto, width, aboutMottoStyle);
                aboutAffiliationHeight = NoteHeight(AboutAffiliation, width, aboutAffiliationStyle);
            }

            float bodyTop = headingTop + aboutHeadingHeight + paragraphGap;
            float bodyEnd = bodyTop;
            foreach (float height in aboutParagraphHeights) bodyEnd += height + paragraphGap;
            float philosophyRuleTop = bodyEnd;
            float philosophyTop = philosophyRuleTop + paragraphGap;
            bodyEnd = philosophyTop + aboutPhilosophyHeight + paragraphGap;
            float mottoTop = bodyEnd + 22;
            float linkTop = mottoTop + aboutMottoHeight + 37;
            float affiliationTop = linkTop + 39;
            float contentHeight = affiliationTop + aboutAffiliationHeight + 18;

            globalScroll = BeginSmoothScrollView(ScrollSurface.Global, viewport, globalScroll,
                new Rect(0, 0, contentWidth, contentHeight));
            try
            {
                Text(new Rect(inset, 16, width, 38), "TLD Mod Manager", 27, Ink, true, TextAnchor.MiddleCenter);
                Text(new Rect(inset, 55, width, 28), aboutVersionLabel, 18, Muted, alignment: TextAnchor.MiddleCenter);
                Note(new Rect(inset, 88, width, 32), "Developed by <b>gizlikodlar</b>", Ink, aboutAuthorStyle);
                Rule(inset, 132, width);
                Note(new Rect(inset, headingTop, width, aboutHeadingHeight), AboutHeading, Ink, heading);
                for (int index = 0; index < AboutParagraphs.Length; index++)
                {
                    float height = aboutParagraphHeights[index];
                    Note(new Rect(inset, bodyTop, width, height), AboutParagraphs[index], Ink);
                    bodyTop += height + paragraphGap;
                }
                Rule(inset, philosophyRuleTop, width);
                Note(new Rect(inset, philosophyTop, width, aboutPhilosophyHeight), AboutPhilosophy, Ink, aboutPhilosophyStyle);
                Rule(inset, bodyEnd, width);
                Note(new Rect(inset, mottoTop, width, aboutMottoHeight), AboutMotto, Ink, aboutMottoStyle);
                Rule(inset, linkTop - 18, width);
                DrawAboutRepository(contentWidth / 2, linkTop);
                Note(new Rect(inset, affiliationTop, width, aboutAffiliationHeight), AboutAffiliation, Muted, aboutAffiliationStyle);
            }
            finally { EndSmoothScrollView(); }
        }

        private void DrawAboutRepository(float center, float top)
        {
            const string label = "GitHub Repository";
            const float iconWidth = 20, iconGap = 10;
            float textWidth = CatalogLinkLabelWidth(label);
            float linkWidth = iconWidth + iconGap + textWidth + 2;
            var area = new Rect(center - linkWidth / 2, top, linkWidth, 32);
            Color tint = area.Contains(Event.current.mousePosition) ? Green : Ink;
            Icon(GitHubIcon, new Rect(area.x, area.center.y - iconWidth / 2, iconWidth, iconWidth), tint);
            float x = area.x + iconWidth + iconGap;
            Text(new Rect(x, area.y, textWidth + 2, area.height), label, 17, tint);
            Rounded(new Rect(x, area.yMax - 4, textWidth, 1), tint, radius: 0);
            if (Click(area, AboutRepository)) OpenDocumentation(AboutRepository);
        }
    }
}
