# Aurelia

Aurelia là ứng dụng WinUI phát FLAC, WAV trên máy và FLAC từ Google Drive. Chọn **Mở file trên máy** để bắt đầu phát file local. Nút **Tạm dừng** giữ vị trí đang nghe. Kéo thanh **Vị trí phát** hoặc chọn thanh và dùng phím mũi tên để tua.

## Chạy trên máy phát triển

Cần .NET 10 SDK x64, Windows 11 x64 được khuyến nghị, và công cụ WinUI. Nếu dùng Visual Studio, cài workload **WinUI application development** rồi mở `Aurelia.slnx`. Chạy `Aurelia.App` với kiến trúc x64. Với dòng lệnh PowerShell từ thư mục repo:

```powershell
dotnet --list-sdks
dotnet build .\Aurelia.slnx -p:Platform=x64
dotnet test .\Aurelia.Tests\Aurelia.Tests.csproj -p:Platform=x64
dotnet run --project .\Aurelia.App\Aurelia.App.csproj -p:Platform=x64
```

## Tạo gói beta x64

Dùng .NET 10 SDK x64 trên Windows và chạy từ thư mục repo.

```powershell
.\scripts\Publish-Beta.ps1
```

Script tạo `Aurelia.App/bin/beta/Aurelia-Beta-Windows-x64.zip` và in mã SHA-256. Gói có sẵn runtime để mở `Aurelia/Aurelia.App.exe` sau khi giải nén. Dùng `-DotNetPath` nếu SDK nằm ngoài PATH hoặc `-NoRestore` nếu đã restore dự án. Để đính kèm bộ mẫu, truyền `-SamplesDirectory` trỏ tới thư mục có `Aurelia-beta-24-96.flac` và `Aurelia-beta-24-96.lrc`. [Các bước kiểm thử beta](docs/KIEM-THU.md)

## Kiểm tra phát

1. Mở lần lượt một FLAC stereo 16 bit / 44,1 kHz và một FLAC stereo 24 bit / 96 kHz. Mở thêm một WAV PCM nếu có.
2. Nghe vài giây, tạm dừng và kiểm tra đồng hồ đứng yên. Tua lúc tạm dừng, tiếp tục phát rồi tua lần nữa. Khi hết bài, nút **Phát** bắt đầu lại từ đầu.
3. Đổi sang file thứ hai khi đang phát. Vị trí phải về đầu và thông số nguồn thay đổi theo file mới.

FLAC lấy thông số nguồn từ `STREAMINFO` và giải mã qua Media Foundation. Với WASAPI Shared, định dạng luồng có thể khác thông số nguồn, và Windows có thể chuyển đổi thêm theo cấu hình thiết bị. Giá trị vị trí dùng số byte đã render do WASAPI cung cấp, cộng vị trí bắt đầu sau lần tua gần nhất.

Để chạy ca tự động trên thiết bị âm thanh mặc định, dùng mẫu FLAC stereo 24 bit / 96 kHz dài ít nhất 5 giây. Chạy PowerShell trên máy Windows có thiết bị phát và .NET 10 SDK.

```powershell
$env:AURELIA_SMOKE_FLAC = 'C:\duong-dan\Aurelia-beta-24-96.flac'
dotnet test .\Aurelia.Tests\Aurelia.Tests.csproj -p:Platform=x64 --filter FullyQualifiedName~LocalPlaybackTests
```

Ca này kiểm tra đồng hồ phát khi tạm dừng, tua khi đang phát hoặc tạm dừng, tiếp tục và phát lại sau khi hết bài. Bộ test mặc định bỏ qua ca phần cứng nếu chưa đặt đường dẫn mẫu.

## Kết quả kiểm tra beta x64

- Build Release x64 bằng .NET SDK 10.0.404 trên Windows 10 22H2 build 19045. 24 ca tự động mặc định và ca WASAPI trên thiết bị thật đều đạt khi bật mẫu 24/96.
- Bản ZIP giải nén được, khởi chạy bằng runtime đi kèm và phát được mẫu FLAC 24/96 với lời `.lrc` trên Windows 10.
- Phát, tạm dừng, tiếp tục và tua qua WASAPI Shared với FLAC local stereo 16 bit / 44,1 kHz, FLAC local 24 bit / 96 kHz và WAV PCM 24 bit / 96 kHz. Với FLAC 24/96, PCM giải mã và luồng WASAPI đều báo 24 bit / 96 kHz. Bộ trộn của thiết bị thử báo float 32 bit / 48 kHz.
- Tải một FLAC thật 24 bit / 48 kHz từ Drive vào bộ nhớ đệm thử trống và quan sát tiến độ. Cùng bài phát và tua được từ bản sao local. Định dạng âm thanh và 4.092 byte PCM đầu sau giải mã khớp giữa hai đường phát.
- Với cùng mẫu FLAC tổng hợp 24 bit / 96 kHz, bản tải qua Google Drive thật khớp từng byte với bản local. Cả hai phát, tạm dừng, tua và tiếp tục thành công qua WASAPI Shared. Thông số âm thanh và 4.092 byte PCM đầu sau giải mã khớp nhau. Kiểm tra metadata và tải mẫu 340.569 byte vào cache trống mất 1,80 giây trong lượt thử.
- Trên giao diện với thư viện thử riêng, mẫu 24/96 từ Drive thật phát được và bấm dòng lời tua đúng 0:04. Sau khi đóng và mở lại, bài vẫn phát được và giữ độ lệch lời 100 ms. Nhật ký hai tiến trình cho thấy lượt đầu tải nội dung đúng một lần, lượt sau kiểm tra metadata thành công rồi phát từ bản đã tải.
- Giao diện tô sáng lời theo thời gian, bấm dòng ở mốc 0:04 tua đúng vị trí. Sau khi khởi động lại, thư viện Drive xuất hiện và độ lệch lời 100 ms của mẫu local được giữ. Một bài Drive đã cấp quyền phát và hiển thị lời đồng bộ LRCLIB.
- Đã hủy thao tác trong Aurelia hai lần khi đang chờ Google Picker. Nút thêm bài dùng lại được ngay, thư viện vẫn giữ đủ 5 bài thử. Khi chuyển từ một bài Drive có lời LRCLIB sang bài chưa tìm thấy lời khớp, Aurelia bỏ lời bài cũ và bài mới tiếp tục phát.
- Kiểm thử mô phỏng xác nhận phát từ cache sau khi mở lại trong điều kiện mất mạng, giữ file đang mở khi dọn cache, tải lại khi luồng gián đoạn, xử lý giới hạn yêu cầu và chặn file đã mất quyền. Các ca này dùng bộ nhớ đệm thử riêng.
- Trên giao diện thử với Drive mô phỏng, cùng một FLAC 24/96 phát từ máy và từ thư viện với thông số âm thanh giống nhau. Đổi sang bài khác khi tải dở hủy lượt tải và dọn file `.part`. Sau khi tải lại, SHA-256 của bản lưu khớp file local. Mở phiên mới trong điều kiện mất kết nối mô phỏng vẫn phát được bản 24/96 và hiển thị lời đã lưu.

Trên thiết bị thử, giảm bộ đệm yêu cầu của WASAPI Shared từ 200 ms xuống 50 ms làm vị trí render sau lệnh tạm dừng chỉ tiến thêm khoảng 65–71 ms, so với khoảng 211–220 ms trước đó. Ba lượt với mỗi mẫu FLAC 24/96, FLAC 16/44,1 và WAV 24/96 đều đạt khi tiếp tục, tua lúc đang phát hoặc tạm dừng, và phát lại sau khi hết bài.

Kết quả đối chiếu PCM lấy ở đầu ra bộ giải mã. Mốc kiểm tra trên Windows 11 x64 sạch còn cần chạy với cùng một FLAC 24/96 ở cả local và Drive. Chưa thử USB DAC.

[Hướng dẫn WinUI 3](https://learn.microsoft.com/en-us/windows/apps/get-started/start-here?pivots=winui3-unpackaged-csharp&tabs=csharp%2Ccsharp-unpackaged) · [NAudio WasapiPlayer](https://github.com/naudio/NAudio/blob/main/Docs/WasapiPlayer.md)

## Thêm và nghe FLAC từ Google Drive

1. Trong cùng một Google Cloud project, bật **Google Drive API** và **Google Picker API**. Thiết lập Google Auth platform. Nếu ứng dụng dùng chế độ **External / Testing**, thêm tài khoản thử vào **Audience → Test users**.
2. Trong **Clients**, tạo OAuth client loại **Desktop app**. Tải JSON và lưu thành `%LOCALAPPDATA%\Aurelia\google-oauth-desktop.json`. Tạo thư mục `Aurelia` tại đó nếu cần. Giữ file cấu hình ngoài repo.
3. Chạy Aurelia bằng .NET 10 SDK. Bản chạy thử dùng thêm ASP.NET Core 10 Runtime cho callback trên `127.0.0.1`. Runtime này có sẵn khi cài SDK.
4. Bấm **Thêm từ Google Drive**, đăng nhập và chọn một hoặc nhiều file `.flac` trong trình duyệt. Các bài đã chọn sẽ hiện trong **Thư viện Google Drive** và còn ở đó sau khi mở lại Aurelia.
5. Chọn một bài rồi bấm **Phát bài đã chọn**. Aurelia kiểm tra quyền và phiên bản file trên Drive, tải bài vào bộ nhớ đệm khi cần, rồi phát. Bấm **Hủy** hoặc chọn bài khác nếu muốn dừng lần tải đang chạy.

Thư viện và các bài đã tải nằm trong `%LOCALAPPDATA%\Aurelia` và được giữ sau khi đóng ứng dụng. Khi phát lại, Aurelia dùng bản đã tải nếu phiên bản file vẫn trùng với bản trên Drive. Bộ nhớ đệm giới hạn 1 GiB và ưu tiên dọn những bài lâu nhất chưa phát khi cần thêm chỗ. Bấm **Bộ nhớ đệm** để xem dung lượng hoặc dọn các bản đã tải. Aurelia giữ lại bài đang mở và danh sách bài trong thư viện.

Khi có mạng, Aurelia kiểm tra lại quyền truy cập và phiên bản file trước khi phát. Nếu không kết nối được với Google, bạn có thể nghe bản đã tải của tài khoản Drive đang kết nối và xem lời đã lưu trên máy. Nếu Google báo file đã xóa hoặc mất quyền, cần cấp lại quyền hoặc chọn lại file để nghe từ Drive hay từ bộ nhớ đệm.

Aurelia lưu kết nối Drive bằng mã hóa theo tài khoản Windows. Nếu Google báo quyền đã hết hạn hoặc bạn cần đổi tài khoản, bấm **Kết nối lại**. **Ngắt kết nối** xóa thông tin đăng nhập đã lưu trên máy và giữ danh sách bài. Khi dự án Google dùng **External / Testing**, bạn có thể cần kết nối lại sau 7 ngày.

[Google Picker cho ứng dụng desktop](https://developers.google.com/workspace/drive/picker/guides/desktop-mobile-picker) · [OAuth cho ứng dụng desktop](https://developers.google.com/identity/protocols/oauth2/native-app)

### Thử nghiệm phát theo từng đoạn từ Drive (C06)

Phép đo dùng một FLAC 42,58 MiB, 24 bit / 44,1 kHz, dài 3 phút 26 giây từ Google Drive thật. Máy thử chạy Windows 10 x64 build 19045 với NAudio 3.3.0, Media Foundation và WASAPI Shared. Mỗi lượt bắt đầu từ bộ nhớ đệm trống. Thời gian bắt đầu phát tính từ lúc kiểm tra metadata trên Drive đến khi WASAPI báo đã render. Lượt tải toàn bộ dùng luồng tải và kiểm tra checksum của Aurelia.

| Cách đọc | Bắt đầu phát (3 lượt) | Tua tới 2:44,8 (3 lượt) |
| --- | --- | --- |
| Đọc theo đoạn 512 KiB | 2,90 / 2,22 / 1,71 giây | 5,88 / 4,90 / 4,05 giây |
| Tải toàn bộ trước | 28,89 / 19,55 / 35,95 giây | 59 / 45 / 43 ms |

Drive trả `206 Partial Content` với `Content-Range` khớp yêu cầu. Mỗi lượt chỉ cần 512 KiB để bắt đầu phát. Khi tua, bộ giải mã đọc thêm ba đoạn chưa tải, bắt đầu ở vị trí byte 33 MiB. Tổng dữ liệu đã đọc sau khi tua là 2 MiB. 1.024 byte PCM đầu tiên sau khi tua khớp với bản tải toàn bộ trong cả ba lượt. [Tài liệu tải theo đoạn của Google Drive](https://developers.google.com/workspace/drive/api/guides/manage-downloads#partial_download)

Để thử đường dự phòng, phép đo bỏ header `Range` để nhận `200 OK`. Bản thử bỏ phản hồi đó, chuyển sang tải toàn bộ kèm kiểm tra checksum và bắt đầu phát sau 27,23 giây.

Beta tiếp tục tải toàn bộ bài theo yêu cầu trước khi phát. Đọc theo đoạn rút ngắn thời gian mở bài trên mạng thử, nhưng khi tua tới vùng chưa tải vẫn phải chờ nhiều giây. Phép đo thực hiện trên một file và một kết nối. Độ ổn định khi phát liên tục và khi mạng thay đổi vẫn cần đo trước khi đưa cách phát theo từng đoạn vào ứng dụng.

## Lời đồng bộ từ file .lrc

- Với bài trên máy, đặt file `.lrc` UTF-8 cùng thư mục và cùng tên với file nhạc, ví dụ `Bai hat.flac` và `Bai hat.lrc`. Aurelia sẽ tìm lời khi mở bài.
- Với bài trên máy hoặc Drive, hãy phát bài rồi chọn **Chọn file lời (.lrc)** trong mục **Lời bài hát**. Bản lời chọn thủ công được lưu theo bài trên máy.
- Aurelia tô sáng dòng đang phát. Bấm một dòng để tua đến đó hoặc bỏ chọn **Tự cuộn lời** để đọc các dòng khác. Dùng **Sớm 100 ms**, **Trễ 100 ms** hoặc **Đặt lại** để chỉnh độ lệch theo bài. Mức chỉnh được lưu và cộng với `[offset:...]` của file.

Khi không có file lời, Aurelia tự tìm trên [LRCLIB](https://lrclib.net/docs). Với bài Drive có tên dạng `Tên bài - Nghệ sĩ.flac`, ứng dụng có thể bắt đầu tìm trong lúc tải nhạc. Aurelia kiểm tra lại bằng thông tin đọc từ file và thời lượng thật trước khi dùng lời. Lời đã khớp được lưu trên máy theo phiên bản file. Lời đồng bộ được ưu tiên, còn lời thường được hiển thị nếu có. Lỗi mạng hoặc kết quả không rõ ràng không làm gián đoạn phát nhạc. Bạn vẫn có thể chọn `.lrc` để thay bản lời tự động.

LRCLIB nhận tên bài, nghệ sĩ và album nếu có để tìm lời. Thời lượng được đối chiếu trên máy. File nhạc và thông tin đăng nhập Drive không được gửi tới LRCLIB.

Ví dụ file lời UTF-8 để thử với một đoạn nhạc ngắn:

```text
[00:01.00]Đây là dòng đầu tiên
[00:04.50]Đây là dòng thứ hai
[00:08.00]Đây là dòng thứ ba
```
