using System.Runtime.InteropServices;

namespace MySmartWorkSpace.Tools.SetupLauncher;

/// <summary>What the progress dialog shows; polled on a timer, written by the copy thread.</summary>
internal interface IProgressSource
{
    /// <summary>Percent 0..100.</summary>
    int Percent { get; }

    string Text { get; }

    bool Finished { get; }
}

/// <summary>Win32 (TaskDialog / MessageBox) calls; no UI framework, so the launcher stays small and starts fast.</summary>
internal static class Native
{
    private const uint TdfAllowDialogCancellation = 0x0008;
    private const uint TdfShowProgressBar = 0x0200;
    private const uint TdfCallbackTimer = 0x0800;
    private const uint TdcbfCancelButton = 0x0008;

    private const uint TdnCreated = 0;
    private const uint TdnTimer = 4;
    private const uint WmUser = 0x0400;
    private const uint TdmClickButton = WmUser + 102;
    private const uint TdmSetProgressBarRange = WmUser + 105;
    private const uint TdmSetProgressBarPos = WmUser + 106;
    private const uint TdmSetElementText = WmUser + 108;
    private const nint TdeContent = 0;
    private const int IdCancel = 2;

    private const uint MbOk = 0x0;
    private const uint MbIconError = 0x10;
    private const uint MbSetForeground = 0x10000;

    private delegate int TaskDialogCallback(IntPtr hwnd, uint message, nint wParam, nint lParam, nint data);

    /// <summary>Shows the progress dialog until the source is finished or the user cancels. Returns false on cancel.</summary>
    public static bool ShowProgress(string title, string instruction, IProgressSource source)
    {
        var finishedByWork = false;
        var lastText = source.Text;
        TaskDialogCallback callback = (hwnd, message, _, _, _) =>
        {
            if (message == TdnCreated)
            {
                SendMessage(hwnd, TdmSetProgressBarRange, 0, 100 << 16);
            }
            else if (message == TdnTimer)
            {
                SendMessage(hwnd, TdmSetProgressBarPos, source.Percent, 0);
                var text = source.Text;
                if (text != lastText)
                {
                    lastText = text;
                    var pointer = Marshal.StringToHGlobalUni(text);
                    try
                    {
                        SendMessage(hwnd, TdmSetElementText, TdeContent, pointer);
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pointer);
                    }
                }

                if (source.Finished)
                {
                    finishedByWork = true;
                    SendMessage(hwnd, TdmClickButton, IdCancel, 0);
                }
            }

            return 0;
        };

        var titlePointer = Marshal.StringToHGlobalUni(title);
        var instructionPointer = Marshal.StringToHGlobalUni(instruction);
        var contentPointer = Marshal.StringToHGlobalUni(lastText);
        try
        {
            var config = new TaskDialogConfig
            {
                cbSize = (uint)Marshal.SizeOf<TaskDialogConfig>(),
                dwFlags = TdfAllowDialogCancellation | TdfShowProgressBar | TdfCallbackTimer,
                dwCommonButtons = TdcbfCancelButton,
                pszWindowTitle = titlePointer,
                pszMainInstruction = instructionPointer,
                pszContent = contentPointer,
                pfCallback = Marshal.GetFunctionPointerForDelegate(callback),
                cxWidth = 220,
            };
            var hr = TaskDialogIndirect(ref config, out _, out _, out _);
            GC.KeepAlive(callback);
            // If the dialog cannot be created (hr != 0) the work simply continues without a window.
            return hr != 0 || finishedByWork;
        }
        finally
        {
            Marshal.FreeHGlobal(titlePointer);
            Marshal.FreeHGlobal(instructionPointer);
            Marshal.FreeHGlobal(contentPointer);
        }
    }

    public static void ShowError(string title, string message) =>
        MessageBoxW(IntPtr.Zero, message, title, MbOk | MbIconError | MbSetForeground);

    /// <summary>True if the Windows display language is German.</summary>
    public static bool IsGermanUi() => (GetUserDefaultUILanguage() & 0xFF) == 0x07;

    // Packed like the native TASKDIALOGCONFIG (pshpack1.h); strings are passed as pointers.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct TaskDialogConfig
    {
        public uint cbSize;
        public IntPtr hwndParent;
        public IntPtr hInstance;
        public uint dwFlags;
        public uint dwCommonButtons;
        public IntPtr pszWindowTitle;
        public IntPtr hMainIcon;
        public IntPtr pszMainInstruction;
        public IntPtr pszContent;
        public uint cButtons;
        public IntPtr pButtons;
        public int nDefaultButton;
        public uint cRadioButtons;
        public IntPtr pRadioButtons;
        public int nDefaultRadioButton;
        public IntPtr pszVerificationText;
        public IntPtr pszExpandedInformation;
        public IntPtr pszExpandedControlText;
        public IntPtr pszCollapsedControlText;
        public IntPtr hFooterIcon;
        public IntPtr pszFooter;
        public IntPtr pfCallback;
        public IntPtr lpCallbackData;
        public uint cxWidth;
    }

    [DllImport("comctl32.dll")]
    private static extern int TaskDialogIndirect(ref TaskDialogConfig config, out int button, out int radioButton, out int verificationFlagChecked);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(IntPtr hwnd, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hwnd, string text, string caption, uint type);

    [DllImport("kernel32.dll")]
    private static extern ushort GetUserDefaultUILanguage();
}
