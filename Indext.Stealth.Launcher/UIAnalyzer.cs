using System;
using System.Text;
using System.Windows.Automation;
using System.Diagnostics;
using System.Linq;

namespace Indext.Stealth.Launcher
{
    internal class UIAnalyzer
    {
        public void FindAndClickElement(string elementName)
        {
            AutomationElement root = AutomationElement.RootElement;

            Condition condition = new PropertyCondition(AutomationElement.NameProperty, elementName);
            AutomationElement target = root.FindFirst(TreeScope.Descendants, condition);

            if (target != null)
            {
                System.Windows.Rect rect = target.Current.BoundingRectangle;
                int centerX = (int)(rect.Left + rect.Width / 2);
                int centerY = (int)(rect.Top + rect.Height / 2);
                var actor = new InputSimulator();
                actor.ClickAt(centerX, centerY);
            }
        }


        public string GetElementList()
        {
            StringBuilder sb = new StringBuilder();
            var edgeProcess = Process.GetProcessesByName("msedge").FirstOrDefault();
            if (edgeProcess == null) return "Edge not found";

            AutomationElement edgeWindow = AutomationElement.FromHandle(edgeProcess.MainWindowHandle);
            if (edgeWindow == null) return "Window not found";

            Condition condition = new PropertyCondition(AutomationElement.IsControlElementProperty, true);
            AutomationElementCollection elements = edgeWindow.FindAll(TreeScope.Descendants, condition);


            var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
            sb.AppendLine($"SCREEN_SIZE:{screen.Width}x{screen.Height}");


            int count = 0;
                ControlType[] interestingTypes = {
                ControlType.Button,
                ControlType.Edit,
                ControlType.Hyperlink,
                ControlType.ListItem,
                ControlType.TabItem,
                ControlType.MenuItem
            };

            foreach (AutomationElement el in elements)
            {
                try
                {
                    var cur = el.Current;

                    if (cur.IsOffscreen) continue;
                    var rect = cur.BoundingRectangle;
                    if (rect.Width <= 0 || rect.Height <= 0 || rect.Left < 0 || rect.Top < 0) continue;

                    if (!interestingTypes.Contains(cur.ControlType)) continue;

                    string name = string.IsNullOrWhiteSpace(cur.Name) ? "[Unnamed]" : cur.Name;
                    string type = cur.ControlType.ProgrammaticName.Replace("ControlType.", "");

                    int cx = (int)(rect.Left + rect.Width / 2);
                    int cy = (int)(rect.Top + rect.Height / 2);

                    sb.AppendLine($"{type}:{name}|{cx},{cy}|size:{rect.Width}x{rect.Height}");
                    count++;
                }
                catch { }

                if (count > 100) break;
            }

            return sb.ToString();
        }
    }
}
