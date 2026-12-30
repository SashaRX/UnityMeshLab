// GuidePageView.cs — a page of the guide drawn in the pane: its blocks laid out once for a
// width and only those in view drawn, so a long page costs a frame nothing.
//
// A table is drawn as terms and what they mean, one under the other: a pane beside a tab
// is too narrow for columns. A link's words are coloured in the text, and the links
// themselves are buttons under it, on one line while they fit.
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace SashaRX.MeshLab
{
    internal sealed class GuidePageView
    {
        // A label at its place: a page is a column of these.
        struct Piece
        {
            internal Rect Rect;
            internal GUIStyle Style;
            internal GUIContent Content;
            internal string Link;
            internal bool Note;
        }

        readonly List<Piece> pieces = new List<Piece>();
        IReadOnlyList<GuideBlock> laidOut;
        float width, height;
        bool proSkin;

        /// <summary>
        /// Draws the blocks in a column <paramref name="wide"/> px wide of the layout being drawn. The link pressed comes
        /// back, null for none. <paramref name="view"/> is the part of the column on the screen.
        /// </summary>
        internal string Draw(IReadOnlyList<GuideBlock> blocks, float wide, Rect view)
        {
            if (!ReferenceEquals(blocks, laidOut) || !Mathf.Approximately(wide, width) || proSkin != EditorGUIUtility.isProSkin)
                Lay(blocks, wide);
            Rect all = GUILayoutUtility.GetRect(wide, height, GUILayout.Width(wide), GUILayout.Height(height));
            string pressed = null;
            for (int i = 0; i < pieces.Count; i++)
            {
                var piece = pieces[i];
                var rect = new Rect(all.x + piece.Rect.x, all.y + piece.Rect.y, piece.Rect.width, piece.Rect.height);
                // A page is hundreds of labels: those scrolled out are left alone (a link keeps its control for the click).
                bool seen = rect.yMax >= view.yMin && rect.y <= view.yMax;
                if (piece.Link != null)
                {
                    EditorGUIUtility.AddCursorRect(rect, MouseCursor.Link);
                    if (GUI.Button(rect, piece.Content, piece.Style)) pressed = piece.Link;
                    continue;
                }
                if (!seen || Event.current.type != EventType.Repaint) continue;
                if (piece.Note) EditorGUI.DrawRect(new Rect(all.x, rect.y - 3f, wide, rect.height + 6f), UiTheme.GuideNote);
                piece.Style.Draw(rect, piece.Content, false, false, false, false);
            }
            return pressed;
        }

        void Lay(IReadOnlyList<GuideBlock> blocks, float wide)
        {
            laidOut = blocks;
            width = wide;
            proSkin = EditorGUIUtility.isProSkin;
            pieces.Clear();
            height = 0f;
            foreach (var block in blocks) Lay(block);
        }

        void Lay(GuideBlock block)
        {
            switch (block.Kind)
            {
                case GuideBlockKind.Mark:
                    return;
                case GuideBlockKind.Heading:
                    height += block.Level <= 2 ? 10f : 6f;
                    Put(block.Text, block.Level <= 2 ? Heading : Term, 0f);
                    break;
                case GuideBlockKind.Bullet:
                case GuideBlockKind.Number:
                    float indent = UiTheme.GuideIndent * (block.Level + 1);
                    float top = height;
                    Put(block.Text, Body, indent);
                    pieces.Add(new Piece
                    {
                        Rect = new Rect(indent - UiTheme.GuideIndent, top, UiTheme.GuideIndent + 4f, EditorGUIUtility.singleLineHeight),
                        Style = Body,
                        Content = new GUIContent(block.Kind == GuideBlockKind.Number ? block.Detail + "." : "\u2022"),
                    });
                    break;
                case GuideBlockKind.Row:
                    height += 2f;
                    Put(block.Text, Term, 0f);
                    if (!string.IsNullOrEmpty(block.Detail)) Put(block.Detail, Body, UiTheme.GuideIndent);
                    break;
                case GuideBlockKind.Note:
                    height += 4f;
                    Put(block.Text, Body, UiTheme.RowGap * 3f, true);
                    height += 4f;
                    break;
                case GuideBlockKind.Code:
                    Put(block.Text, Mono, UiTheme.GuideIndent);
                    break;
                default:
                    Put(block.Text, Body, 0f);
                    break;
            }
            if (block.Links != null) PutLinks(block.Links);
            height += block.Kind == GuideBlockKind.Code ? 0f : 5f;
        }

        void Put(string text, GUIStyle style, float indent, bool note = false)
        {
            var content = new GUIContent(text);
            float wide = Mathf.Max(40f, width - indent - (note ? indent : 0f));
            float tall = style.CalcHeight(content, wide);
            pieces.Add(new Piece { Rect = new Rect(indent, height, wide, tall), Style = style, Content = content, Note = note });
            height += tall;
        }

        void PutLinks(List<GuideLink> links)
        {
            float line = EditorGUIUtility.singleLineHeight, x = UiTheme.GuideIndent;
            foreach (var link in links)
            {
                var content = new GUIContent("\u2192 " + link.Text, link.Target);
                float wide = Mathf.Min(width - UiTheme.GuideIndent, LinkStyle.CalcSize(content).x);
                if (x > UiTheme.GuideIndent && x + wide > width) { height += line; x = UiTheme.GuideIndent; }
                pieces.Add(new Piece { Rect = new Rect(x, height, wide, line), Style = LinkStyle, Content = content, Link = link.Target });
                x += wide + UiTheme.GuideIndent;
            }
            height += line;
        }

        static readonly UiStyle body = new UiStyle(() => new GUIStyle(EditorStyles.label) { wordWrap = true, richText = true, alignment = TextAnchor.UpperLeft });
        static readonly UiStyle term = new UiStyle(() => new GUIStyle(Body) { fontStyle = FontStyle.Bold });
        static readonly UiStyle heading = new UiStyle(() => new GUIStyle(Term) { fontSize = UiTheme.GuideHeadingFontSize + 1 });
        static readonly UiStyle title = new UiStyle(() => new GUIStyle(Term) { fontSize = UiTheme.GuideTitleFontSize });
        static readonly UiStyle mono = new UiStyle(() => new GUIStyle(EditorStyles.miniLabel) { wordWrap = true, richText = false });
        static readonly UiStyle linkStyle = new UiStyle(() => new GUIStyle(EditorStyles.linkLabel) { clipping = TextClipping.Clip });

        internal static GUIStyle Body => body.Value;
        internal static GUIStyle Term => term.Value;
        static GUIStyle Heading => heading.Value;
        internal static GUIStyle Title => title.Value;
        static GUIStyle Mono => mono.Value;
        static GUIStyle LinkStyle => linkStyle.Value;
    }
}
