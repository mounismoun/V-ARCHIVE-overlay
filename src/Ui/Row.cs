using System.Windows.Media;
using VTrack.Storage;

namespace VTrack.Ui;

internal sealed class Row(LedgerRow data, JacketCache? cache = null)
{
    public ImageSource? Jacket => cache?.Image(Play.Title);
    public LedgerRow Data => data;
    public Play Play => Data.Play;
    public string When => DateTimeOffset.FromUnixTimeMilliseconds(Play.At).LocalDateTime.ToString("MM.dd  HH:mm");
    public string Name => string.IsNullOrWhiteSpace(Play.Name) ? "곡명 확인 필요" : Play.Name;
    public string Chart => Play.ChartLabel;
    public string Rate => Format.Rate(Play.Rate);
    public string Change => Data.Status == States.Review ? "—" : Play.Change;
    public string Combo => Play.Combo;
    public string Status => Data.Status;
    public string Tooltip => $"{Name}  ·  {Play.Mode}\n{(string.IsNullOrWhiteSpace(Data.Note) ? "두 번 클릭하여 상세 보기" : Data.Note)}";
    public Brush DiffColor => Play.Improved ? Mint : Play.Rate < Play.Prior ? Rose : Soft;
    public Brush ComboColor => Play.Rate == 10000 ? Gold : Play.Mc == true ? Blue : Soft;
    public Brush StateColor => Status switch { States.Posted => Mint, States.Manual or States.Review or States.Pending or States.Recheck => Gold, States.Error => Rose, _ => Soft };
    public static readonly Brush Mint = Make(90, 235, 201), Blue = Make(150, 183, 255), Gold = Make(255, 196, 104), Soft = Make(167, 178, 198), Rose = Make(255, 138, 153);
    public static SolidColorBrush Make(byte r, byte g, byte b) { var b1 = new SolidColorBrush(Color.FromRgb(r, g, b)); b1.Freeze(); return b1; }
}
