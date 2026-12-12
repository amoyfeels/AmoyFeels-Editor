using System.Text;

namespace AmoyFeels.Editor;

/// <summary>
/// Reusable UTF-8 null-terminated buffer for <c>Brutal.ImGuiApi.ImGui.InputText</c>.
/// </summary>
internal sealed class ImGuiInputBuffer
{
    public byte[] Bytes { get; }

    public ImGuiInputBuffer(int capacity = 256, string initial = "")
    {
        Bytes = new byte[Math.Max(16, capacity)];
        Set(initial);
    }

    public void Set(string value)
    {
        Array.Clear(Bytes);
        if (string.IsNullOrEmpty(value))
            return;
        var written = Encoding.UTF8.GetBytes(value.AsSpan(), Bytes.AsSpan(0, Bytes.Length - 1));
        Bytes[written] = 0;
    }

    public string Value
    {
        get
        {
            var len = Array.IndexOf<byte>(Bytes, 0);
            if (len < 0) len = Bytes.Length;
            return Encoding.UTF8.GetString(Bytes, 0, len);
        }
        set => Set(value);
    }
}
