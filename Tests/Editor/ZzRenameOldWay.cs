// Temporary, on the probe branch only: does a control that goes away between the two halves of a click lose the click?
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab.Tests
{
    public class ZzRenameOldWay
    {
        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void AFieldThatGoesInsideTheClick(bool fieldComesLater, bool anotherFieldAfter)
        {
            var window = ScriptableObject.CreateInstance<TexturePackingDropTestWindow>();
            try
            {
                bool open = !fieldComesLater;
                int pressed = 0;
                string ids = "";
                window.HandleEvent = () =>
                {
                    var e = Event.current;
                    if (open)
                    {
                        EditorGUI.TextField(new Rect(0, 0, 300, 20), "name");
                        if (e.rawType == EventType.MouseDown) open = false;
                    }
                    if (GUI.Button(new Rect(0, 60, 300, 200), "Revert")) pressed++;
                    if (e.rawType != EventType.Layout) ids += $" {e.rawType}:hot {GUIUtility.hotControl}";
                    if (anotherFieldAfter) EditorGUI.TextField(new Rect(0, 300, 300, 20), "another");
                };
                window.wantsMouseMove = true;
                window.ShowUtility();
                void Send(EventType type)
                {
                    window.SendEvent(new Event { type = type, mousePosition = new Vector2(100, 160), button = 0, clickCount = type == EventType.MouseMove ? 0 : 1 });
                    Assert.IsNull(window.Failure);
                }
                Send(EventType.MouseMove);
                open = true;
                Send(EventType.MouseMove);
                Send(EventType.MouseDown);
                Send(EventType.MouseUp);
                Assert.Fail($"PROBE later={fieldComesLater} another={anotherFieldAfter} pressed={pressed}{ids}");
            }
            finally { window.Close(); }
        }
    }
}
