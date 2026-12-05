namespace Aurelia.App;

internal sealed record ExploreTrack(string Id, string Title, string Artist, string Genre, int Cover,
    int ReleaseOrder = 0, int ChartRank = 0);

internal static class ExploreCatalog
{
    public static IReadOnlyList<ExploreTrack> Tracks { get; } = Array.AsReadOnly<ExploreTrack>(
    [
        new("tang-may-khong-ten", "Tầng mây không tên", "Sương Mộc", "Ambient", 4, ReleaseOrder: 1, ChartRank: 5),
        new("phia-ben-kia-suong", "Phía bên kia sương", "Minh Lam", "Ambient", 2, ReleaseOrder: 2, ChartRank: 3),
        new("san-nha-giua-trua", "Sân nhà giữa trưa", "Vũ Thư", "Jazz", 3, ReleaseOrder: 3),
        new("tieng-den-hien", "Tiếng đèn hiên", "Sương Mộc", "Ambient", 4, ReleaseOrder: 4),
        new("qua-khung-cua", "Qua khung cửa", "Mây An", "Indie", 0, ReleaseOrder: 5, ChartRank: 2),
        new("hop-thu-mau-gach", "Hộp thư màu gạch", "Lộc Viên", "Jazz", 5, ReleaseOrder: 6),
        new("den-cuoi-pho", "Đèn cuối phố", "Hạ Nhiên", "Indie", 1, ChartRank: 1),
        new("duoi-mang-tuong-sang", "Dưới mảng tường sáng", "Vũ Thư", "Jazz", 3, ChartRank: 4),
        new("chuyen-xe-sau-cung", "Chuyến xe sau cùng", "Hạ Nhiên", "Indie", 1, ChartRank: 6),
    ]);
}
