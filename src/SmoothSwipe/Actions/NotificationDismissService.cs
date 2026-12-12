using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;

namespace SmoothSwipe.Actions;

/// <summary>
/// Hit-tests a screen coordinate via Windows UI Automation and dismisses a Windows
/// notification toast or Notification Center item if one is located at that point.
/// </summary>
public sealed class NotificationDismissService
{
    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    private int _isProcessing;

    public event Action<string>? NotificationDismissed;

    /// <summary>
    /// Asynchronously checks whether the normalized touchscreen coordinate [0..1]
    /// lies on a Windows notification and invokes its Dismiss button if found.
    /// </summary>
    public void TryDismissAtNormalizedPointAsync(double normX, double normY)
    {
        if (Interlocked.CompareExchange(ref _isProcessing, 1, 0) != 0)
            return;

        int screenW = Math.Max(1, GetSystemMetrics(SM_CXSCREEN));
        int screenH = Math.Max(1, GetSystemMetrics(SM_CYSCREEN));
        int px = Math.Clamp((int)Math.Round(normX * screenW), 0, screenW - 1);
        int py = Math.Clamp((int)Math.Round(normY * screenH), 0, screenH - 1);

        _ = Task.Run(() =>
        {
            try
            {
                if (TryDismissAtScreenPoint(px, py, out string? detail))
                {
                    NotificationDismissed?.Invoke(detail ?? "Notification dismissed");
                }
            }
            catch
            {
                // Ignore UIA transient errors (e.g., toast already closed)
            }
            finally
            {
                Interlocked.Exchange(ref _isProcessing, 0);
            }
        });
    }

    internal static bool TryDismissAtScreenPoint(int screenX, int screenY, out string? detail)
    {
        detail = null;
        var element = AutomationElement.FromPoint(new System.Windows.Point(screenX, screenY));
        if (element is null)
            return false;

        int pid = element.Current.ProcessId;
        if (!IsNotificationHostProcess(pid))
            return false;

        AutomationElement? container = FindNotificationContainer(element);
        if (container is null)
            return false;

        var dismissButton = FindDismissButton(container);
        if (dismissButton is null)
            return false;

        if (dismissButton.TryGetCurrentPattern(InvokePattern.Pattern, out object? patternObj) &&
            patternObj is InvokePattern invokePattern)
        {
            invokePattern.Invoke();
            detail = string.IsNullOrWhiteSpace(container.Current.Name)
                ? "Dismissed notification"
                : $"Dismissed: {Truncate(container.Current.Name, 40)}";
            return true;
        }

        return false;
    }

    private static bool IsNotificationHostProcess(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            using var proc = Process.GetProcessById(pid);
            return string.Equals(proc.ProcessName, "ShellExperienceHost", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static AutomationElement? FindNotificationContainer(AutomationElement start)
    {
        AutomationElement? current = start;
        AutomationElement? windowCandidate = null;
        var walker = TreeWalker.RawViewWalker;

        for (int depth = 0; depth < 16 && current is not null; depth++)
        {
            var ctrlType = current.Current.ControlType;
            string className = current.Current.ClassName ?? string.Empty;
            string autoId = current.Current.AutomationId ?? string.Empty;
            string name = current.Current.Name ?? string.Empty;

            // Prefer the specific notification ListItem (in Notification Center)
            if (ctrlType == ControlType.ListItem)
            {
                return current;
            }

            // Or a toast container / CoreWindow
            if (ctrlType == ControlType.Window ||
                className.Contains("CoreWindow", StringComparison.OrdinalIgnoreCase) ||
                autoId.Contains("Toast", StringComparison.OrdinalIgnoreCase) ||
                autoId.Contains("Notification", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Notification", StringComparison.OrdinalIgnoreCase))
            {
                windowCandidate ??= current;
            }

            current = walker.GetParent(current);
        }

        return windowCandidate;
    }

    private static AutomationElement? FindDismissButton(AutomationElement container)
    {
        var buttonCondition = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
        var buttons = container.FindAll(TreeScope.Descendants, buttonCondition);

        AutomationElement? fallbackClose = null;

        for (int i = 0; i < buttons.Count; i++)
        {
            var btn = buttons[i];
            string autoId = btn.Current.AutomationId ?? string.Empty;
            string name = btn.Current.Name ?? string.Empty;

            if (autoId.Contains("Dismiss", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Dismiss", StringComparison.OrdinalIgnoreCase))
            {
                return btn;
            }

            if (fallbackClose is null &&
                (autoId.Contains("Close", StringComparison.OrdinalIgnoreCase) ||
                 name.Contains("Close", StringComparison.OrdinalIgnoreCase) ||
                 name.Contains("Clear", StringComparison.OrdinalIgnoreCase)))
            {
                fallbackClose = btn;
            }
        }

        return fallbackClose;
    }

    private static string Truncate(string value, int maxLen) =>
        value.Length <= maxLen ? value : value[..(maxLen - 1)] + "…";
}
