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

File `THONG-TIN-BAN-DUNG.json` trong ZIP ghi commit, trạng thái mã nguồn lúc bắt đầu đóng gói và phiên bản .NET đi kèm. Khi báo lỗi, gửi mã SHA-256 của ZIP cùng file này để xác định đúng bản chạy. Khi đóng gói từ mã nguồn tải về dạng ZIP, thông tin Git có giá trị `null`.

Mở `BAT-DAU.txt` sau khi giải nén để xem cách mở ứng dụng, thử mẫu FLAC và chuẩn bị kết nối Drive.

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

Ca này kiểm tra đồng hồ phát khi tạm dừng, tua, tiếp tục, chuyển PEQ khi có bài đang mở và phát lại sau khi hết bài. Bộ test mặc định bỏ qua ca phần cứng nếu chưa đặt đường dẫn mẫu.

## Khám phá

Chọn **Khám phá** để lọc nội dung mẫu theo thể loại, xem mục **Mới phát hành** và **Bảng xếp hạng**, rồi nghe các đoạn nhạc không lời 30 giây đi kèm ứng dụng. Nút **Lưu để nghe sau** giữ các bài đã chọn trên máy qua những lần mở Aurelia. Các mẫu có thể phát khi ngoại tuyến.

## EQ tham số

Mở **Âm thanh → EQ tham số**. Kéo điểm trên đồ thị để chỉnh tần số và gain, hoặc chọn dải để nhập cả Q. Aurelia mở sẵn ba dải và hỗ trợ tối đa 20 dải. Tùy chọn **Preamp tự động** hạ mức theo đỉnh đáp tuyến ước tính. Thiết lập áp dụng cho FLAC và WAV mono hoặc stereo, kể cả FLAC phát từ Drive.

- Nhập tên và bấm **Lưu preset** để giữ cấu hình trên máy. Khi mở lại Aurelia, chọn trong **Preset đã lưu** và bấm **Áp dụng**. Chọn preset đã lưu để sửa và bấm **Cập nhật preset**.
- Dùng **Nhập .txt** để nạp file Equalizer APO hoặc `ParametricEQ.txt` của AutoEq vào bộ chỉnh. **Xuất .txt** ghi cấu hình đang chỉnh, kể cả khi bạn chưa áp dụng.
- File hỗ trợ `Preamp` từ -24 đến 0 dB và các bộ lọc `PK` hoặc `PEQ`, `LSC`, `HSC` có Q. Tần số từ 20 đến 20000 Hz, gain từ -20 đến +20 dB và Q từ 0,1 đến 10. Aurelia bỏ qua bộ lọc `OFF` và báo số dòng khi gặp lệnh hay bộ lọc ngoài phạm vi hỗ trợ. [Định dạng Equalizer APO](https://sourceforge.net/p/equalizerapo/wiki/Configuration%20reference/) · [Mẫu ParametricEQ của AutoEq](https://github.com/jaakkopasanen/AutoEq/blob/master/results/oratory1990/in-ear/Apple%20ME186%20In-Ear%20Headphones/Apple%20ME186%20In-Ear%20Headphones%20ParametricEQ.txt)
- Mở **Preset theo mẫu tai nghe** để tìm mẫu và biến thể trong danh mục ngoại tuyến. **Nạp preset** điền cấu hình vào bộ chỉnh. Danh mục ban đầu có 8 cấu hình AutoEq, gồm hai biến thể Tanchjim Bunny analog và USB. Mỗi cấu hình ghi nguồn đo và dẫn tới file gốc. Thông tin nguồn vẫn đi kèm khi lưu hoặc xuất preset. [Danh mục gốc AutoEq](https://github.com/jaakkopasanen/AutoEq/blob/master/results/INDEX.md) · [Giấy phép MIT của AutoEq](Aurelia.App/Presets/AutoEq-LICENSE.txt)
- Khi đã mở một bài mono hoặc stereo, **Nghe A** trở về EQ đang dùng lúc mở bộ chỉnh. **Nghe B** nghe cấu hình đang chỉnh. Bạn có thể phát hoặc tạm dừng ngay trong hộp thoại. **Đóng** trở về A, **Áp dụng** giữ cấu hình mới, và **Hoàn tác EQ** khôi phục cấu hình cùng trạng thái bật hoặc tắt trước lần áp dụng gần nhất trong phiên.

Khi PEQ tác động, Aurelia xử lý PCM dạng số thực trước WASAPI Shared và giữ tần số lấy mẫu ở đầu ra bộ xử lý. Khi tắt PEQ, Aurelia chuyển PCM từ bộ giải mã trực tiếp sang WASAPI. Bật hoặc tắt trong lúc nghe có thể tạo một khoảng ngắt ngắn khi mở lại luồng tại vị trí đang phát.

## Kiểm tra đầu ra âm thanh

Bấm **Kiểm tra đầu ra** để xem thiết bị mặc định của Windows, định dạng bộ trộn Shared và các định dạng Exclusive mà driver báo có thể nhận. Kết quả phản ánh khả năng định dạng tại thời điểm dò. Mở luồng Exclusive còn phụ thuộc quyền truy cập và thiết bị có đang bận hay không. Khi mở một bài, dòng **Thiết bị phát** cho biết đầu ra thực tế của luồng Aurelia. [Định dạng thiết bị WASAPI](https://learn.microsoft.com/windows/win32/coreaudio/device-formats)

Khi Windows đổi đầu ra mặc định hoặc luồng mất kết nối, Aurelia tạm dừng và giữ bài cùng vị trí nghe. Bấm **Phát** để tiếp tục trên đầu ra hiện được chọn trong Windows. Nếu Windows chưa có đầu ra, kết nối hoặc chọn một thiết bị rồi bấm **Phát** lại. Bạn vẫn có thể tua và chỉnh EQ trong lúc chờ. [Khôi phục đầu ra WASAPI](https://learn.microsoft.com/windows/win32/coreaudio/recovering-from-an-invalid-device-error)

Với tai nghe dùng jack analog cắm vào DAC USB, tên đầu ra là tên DAC mà Windows nhận diện. Chọn preset theo tên tai nghe trong **EQ tham số**.

Bật **Ưu tiên WASAPI Exclusive (thử nghiệm)** để thử mở luồng độc quyền trên thiết bị mặc định. **WASAPI Exclusive** trong thông số bài xác nhận chế độ đang dùng. Nếu thiết bị không có định dạng tương thích cùng tần số lấy mẫu, hoặc Windows từ chối mở luồng, Aurelia dùng Shared và hiển thị lý do. NAudio có thể chuyển đổi độ sâu bit hoặc số kênh để mở Exclusive. Khi luồng Exclusive đang mở, thiết bị đó dành cho Aurelia. Bỏ chọn tùy chọn để về Shared. [Cách WASAPI Exclusive hoạt động](https://naudio.github.io/NAudio/docs/WasapiPlayer.html)

### Kết quả đo trên Realtek, Windows 10 x64 build 19045

| Phép thử | Kết quả |
| --- | --- |
| FLAC 24 bit / 96 kHz, Shared | Luồng PCM 24 bit / 96 kHz. Bộ trộn Windows float 32 bit / 48 kHz. |
| PEQ ngay trước WASAPI | Trên 96.000 mẫu PCM từ FLAC 24/96, preamp -6 dB cho mức RMS -6,0000 dB và đỉnh 0,012530 toàn thang. Khi bypass, bộ phát dùng trực tiếp nguồn giải mã. |
| Bộ lọc đỉnh +6 dB tại 1 kHz, Q 1,4 | Với tín hiệu thử 48 kHz, mức RMS tăng 6,0000 dB ở 1 kHz và 0,0163 dB ở 70 Hz. |
| Exclusive 16 bit / 44,1 kHz stereo | Mở luồng với tín hiệu im lặng. Đồng hồ WASAPI tiến hơn 100 ms ở định dạng PCM 16 bit / 44,1 kHz. |
| Exclusive 96 kHz stereo | Driver không báo định dạng tương thích cho PCM 24 bit, PCM 24 bit trong mẫu 32 bit hay float 32 bit. |

Các giá trị PEQ đo tại luồng số trước WASAPI. Kết quả Exclusive xác nhận định dạng và đồng hồ render trên Realtek. Shared là chế độ mặc định. [Chế độ Exclusive của WASAPI](https://learn.microsoft.com/windows/win32/coreaudio/exclusive-mode-streams)

Trên cùng máy Windows 10, bản x64 cũng phát mẫu FLAC 24 bit / 96 kHz stereo qua đầu ra **Headphones (TempoTec HD USB AUDIO)**. Ở Shared, bộ trộn Windows báo float 32 bit / 48 kHz. Khi bật Exclusive, Aurelia mở luồng PCM 24 bit / 96 kHz stereo và đồng hồ WASAPI tiến khi phát.

Chạy ca Exclusive riêng để đầu ra có thể cấp quyền độc quyền trong lúc phát tín hiệu im lặng.

```powershell
$env:AURELIA_MEASURE_EXCLUSIVE = '1'
dotnet test .\Aurelia.Tests\Aurelia.Tests.csproj -p:Platform=x64 --filter FullyQualifiedName~MeasureExclusivePlaybackOnDefaultDevice --logger 'console;verbosity=detailed'
Remove-Item Env:AURELIA_MEASURE_EXCLUSIVE
```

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
- Kiểm tra khôi phục với Drive thật trên Windows 10 x64. Aurelia dọn file tải dở sau khi hủy, tải lại đúng checksum và phát từ cache ở tiến trình mới. Phản hồi `404` và `invalid_grant` từ Google được kiểm tra riêng. [Kết quả khôi phục Drive](docs/KIEM-THU.md#kết-quả-khôi-phục-drive-thật)

Trên thiết bị thử, giảm bộ đệm yêu cầu của WASAPI Shared từ 200 ms xuống 50 ms làm vị trí render sau lệnh tạm dừng chỉ tiến thêm khoảng 65–71 ms, so với khoảng 211–220 ms trước đó. Ba lượt với mỗi mẫu FLAC 24/96, FLAC 16/44,1 và WAV 24/96 đều đạt khi tiếp tục, tua lúc đang phát hoặc tạm dừng, và phát lại sau khi hết bài.

Kết quả đối chiếu PCM lấy ở đầu ra bộ giải mã. Mốc kiểm tra trên Windows 11 x64 sạch còn cần chạy với cùng một FLAC 24/96 ở cả local và Drive.

[Hướng dẫn WinUI 3](https://learn.microsoft.com/en-us/windows/apps/get-started/start-here?pivots=winui3-unpackaged-csharp&tabs=csharp%2Ccsharp-unpackaged) · [NAudio WasapiPlayer](https://github.com/naudio/NAudio/blob/main/Docs/WasapiPlayer.md)

## Thêm và nghe FLAC từ Google Drive

1. Trong cùng một Google Cloud project, bật **Google Drive API** và **Google Picker API**. Thiết lập Google Auth platform. Nếu ứng dụng dùng chế độ **External / Testing**, thêm tài khoản thử vào **Audience → Test users**.
2. Trong **Clients**, tạo OAuth client loại **Desktop app**. Tải JSON và lưu thành `%LOCALAPPDATA%\Aurelia\google-oauth-desktop.json`. Tạo thư mục `Aurelia` tại đó nếu cần. Giữ file cấu hình ngoài repo.
3. Chạy Aurelia bằng .NET 10 SDK. Bản chạy thử dùng thêm ASP.NET Core 10 Runtime cho callback trên `127.0.0.1`. Runtime này có sẵn khi cài SDK.
4. Bấm **Thêm từ Google Drive**, đăng nhập rồi chọn file `.flac` hoặc thư mục trong trình duyệt. Các bài được nhập sẽ hiện trong **Thư viện Google Drive** và còn ở đó sau khi mở lại Aurelia.
5. Chọn một bài rồi bấm **Phát bài đã chọn**. Aurelia kiểm tra quyền và phiên bản file trên Drive, tải bài vào bộ nhớ đệm khi cần, rồi phát. Bấm **Hủy** hoặc chọn bài khác nếu muốn dừng lần tải đang chạy.

Khi chọn thư mục, Aurelia nhập thông tin các FLAC nằm trực tiếp trong đó mà Drive cho phép ứng dụng đọc bằng quyền `drive.file` và ghi nhớ thư mục. Nếu Drive không trả về các file bạn cần, hãy chọn chúng trực tiếp trong Google Picker. Aurelia nhận diện các bài đã có theo mã file trong cùng tài khoản. [Google Picker cho ứng dụng desktop](https://developers.google.com/workspace/drive/picker/guides/desktop-mobile-picker) · [Phạm vi quyền Google Drive](https://developers.google.com/workspace/drive/api/guides/api-specific-auth)

Bấm **Cập nhật thư mục** để kiểm tra các thư mục đã ghi nhớ của tài khoản Drive đang kết nối. Aurelia hiện số bài mới và số bài có thông tin thay đổi. Các mục vắng trong kết quả vẫn nằm trong thư viện. Aurelia tải nội dung FLAC khi bạn phát hoặc giữ ngoại tuyến. Với thư mục đã nhập từ bản cũ, hãy chọn lại thư mục một lần để Aurelia ghi nhớ.

Mở mũi tên cạnh **Cập nhật thư mục** rồi chọn **Quản lý thư mục** để xem các thư mục đang theo dõi. Chọn một thư mục rồi bấm **Cập nhật đã chọn** hoặc **Bỏ theo dõi**. Bỏ theo dõi chỉ gỡ thư mục khỏi các lần cập nhật tiếp theo. Các bài đã nhập và bản giữ ngoại tuyến vẫn dùng được theo quyền truy cập hiện tại. Bạn có thể chọn lại thư mục qua Google Picker để theo dõi tiếp.

Bấm **Xem bài trong thư viện** để đóng hộp quản lý và lọc thư viện theo thư mục đang chọn, kể cả thư mục có cảnh báo. Aurelia dùng danh sách bài đã lưu và giữ các bộ lọc bài đang bật.

Trong **Quản lý thư mục**, mỗi thư mục hiện thời điểm đọc thành công gần nhất theo giờ trên máy. Mốc này được lưu sau khi nhập hoặc cập nhật danh sách, kể cả khi không có bài mới. Nếu lần kiểm tra bị hủy hoặc thư mục tạm thời mất quyền truy cập, Aurelia giữ mốc cũ. Thư mục đã lưu ở phiên bản trước sẽ có mốc sau lần cập nhật thành công tiếp theo.

Nếu Drive báo không đọc được một thư mục, **Quản lý thư mục** hiện cảnh báo cùng thời điểm kiểm tra. Danh sách bài và mốc thành công trước đó vẫn được giữ. Cảnh báo được lưu qua các lần mở app và tự biến mất khi thư mục được đọc thành công. Mất mạng, lỗi quyền của cả lượt kiểm tra hoặc thao tác hủy giữ nguyên trạng thái đã lưu.

Bấm **Xem cảnh báo** trên thông báo sau lượt cập nhật để mở **Quản lý thư mục** với bộ lọc **Chỉ hiện cảnh báo** đã bật. Bỏ chọn bộ lọc để xem mọi thư mục đã theo dõi.

Khi có cảnh báo, bấm **Thử lại thư mục có cảnh báo** trong **Quản lý thư mục** để kiểm tra lại nhóm đó. Aurelia bỏ qua thư mục đã đọc được hoặc đã đổi trạng thái theo dõi kể từ khi mở hộp thoại. Sau lượt thử, mở lại **Quản lý thư mục** để xem mục nào vẫn cần kiểm tra quyền.

Khi ô tìm kiếm thu hẹp danh sách cảnh báo, bấm **Thử lại cảnh báo đã lọc** để chỉ kiểm tra các thư mục có cảnh báo đang hiện. Số trên mỗi nút cho biết phạm vi của lượt thử.

Chọn một thư mục trong **Quản lý thư mục** rồi bấm **Mở trên Google Drive** để kiểm tra thư mục bằng tài khoản đang dùng trong trình duyệt. Hộp quản lý vẫn mở để bạn cập nhật lại khi quay về. Nếu Drive yêu cầu khóa truy cập dành cho thư mục chia sẻ qua liên kết, hãy dùng liên kết gốc người sở hữu đã gửi.

Bấm **Sao chép liên kết** để dán địa chỉ của thư mục đã chọn vào hồ sơ trình duyệt đang dùng đúng tài khoản Google. Nút này sao chép cùng địa chỉ với **Mở trên Google Drive**.

Dùng ô **Tìm theo tên hoặc mã thư mục** trong **Quản lý thư mục** để thu hẹp danh sách. Bạn có thể gõ tên tiếng Việt có dấu hoặc không dấu, hoặc dùng một phần mã để phân biệt các thư mục trùng tên. Khi có thư mục không đọc được, bật **Chỉ hiện cảnh báo** để tìm trong nhóm đó. **Cập nhật tất cả** và **Thử lại thư mục có cảnh báo** vẫn áp dụng theo phạm vi ghi trên nút.

Chọn **Tự cập nhật khi mở Aurelia…** trong cùng menu để bật một lượt kiểm tra các thư mục đã theo dõi mỗi lần mở app. Tùy chọn mặc định tắt và được lưu cho từng tài khoản Drive. Aurelia chờ tối đa 30 giây cho lượt kiểm tra Drive. Bạn có thể bấm **Hủy** khi app đang kiểm tra hoặc tiếp tục mở file trên máy. Lượt cập nhật chỉ đọc danh sách bài. File nhạc được tải khi phát hoặc giữ ngoại tuyến.

Chọn thư mục trong **Tất cả thư mục** để xem các bài Aurelia đã đọc được ở lần nhập hoặc cập nhật thành công gần nhất. Bộ lọc dùng được sau khi mở lại ứng dụng, kể cả khi ngoại tuyến, và có thể kết hợp với ô tìm kiếm, album và bộ lọc ngoại tuyến. Với thư mục đã ghi nhớ từ bản cũ, bấm **Cập nhật thư mục** một lần để nạp danh sách bài. Nếu bài được chuyển ra khỏi thư mục, lượt cập nhật sẽ gỡ bài khỏi bộ lọc thư mục đó. Bài vẫn có trong chế độ **Tất cả thư mục**.

Nếu thư mục có cảnh báo đã lưu, tên trong bộ lọc thư viện hiện thêm **Không đọc được**. Bạn vẫn có thể chọn thư mục để xem danh sách bài đã lưu. Dấu cảnh báo biến mất khi cập nhật thành công.

Khi chọn thư mục có cảnh báo, bấm **Xem cảnh báo** ngay dưới bộ lọc để mở **Quản lý thư mục** với đúng thư mục đã chọn. Từ đó, bạn có thể xem thời điểm gặp lỗi hoặc bấm **Cập nhật đã chọn** để thử lại.

Dùng ô tìm kiếm trong thư viện để tìm theo tên file, tiêu đề, nghệ sĩ hoặc album, kể cả khi mất mạng. Bạn có thể gõ tiếng Việt có dấu hoặc không dấu. Aurelia đọc và lưu tag khi chuẩn bị một FLAC để phát hoặc giữ ngoại tuyến. Bài chưa có tag vẫn hiện theo tên file. Di chuột lên một dòng để xem tên file gốc. Bật **Chỉ bài đã giữ ngoại tuyến** để thu hẹp danh sách và kết hợp với ô tìm kiếm.

Mở danh sách **Tất cả album** để chọn một album từ tag đã lưu. Aurelia nhóm theo tên album và nghệ sĩ album trong cùng tài khoản Drive. Nếu thiếu nghệ sĩ album, ứng dụng dùng nghệ sĩ của bài. Bài có số track được xếp trước theo đĩa và số track. Bài thiếu số track xếp sau theo tên file. Có thể dùng ô tìm kiếm, bộ lọc ngoại tuyến và **Phát liên tiếp** ngay trong album. Với bài từng được lưu tag ở bản cũ, Aurelia bổ sung các tag mới ở lần chuẩn bị phát hoặc giữ ngoại tuyến tiếp theo.

Bật **Phát liên tiếp** trước khi bấm **Phát bài đã chọn** để nghe lần lượt những bài đang hiển thị phía sau trong cùng tài khoản. Hàng đợi dùng danh sách lúc bấm phát và tiếp tục theo thứ tự đó khi bạn đổi bộ lọc. Khi bài đang nghe kết thúc, Aurelia chuẩn bị bài kế tiếp. Bài chưa có trong bộ nhớ đệm được tải lúc đó nên có thể phải chờ. Hàng đợi dừng khi hết danh sách, khi bạn hủy lượt tải hoặc khi bài kế tiếp không mở được. Chọn một bài khác rồi bấm **Phát bài đã chọn** để bắt đầu từ vị trí mới.

Thư viện và các bài đã tải nằm trong `%LOCALAPPDATA%\Aurelia` và được giữ sau khi đóng ứng dụng. Khi phát lại, Aurelia dùng bản đã tải nếu phiên bản file vẫn trùng với bản trên Drive. Bộ nhớ đệm giới hạn 1 GiB và ưu tiên dọn những bài lâu nhất chưa phát khi cần thêm chỗ. **Bộ nhớ đệm** hiển thị dung lượng đang dùng và dung lượng đã giữ ngoại tuyến. Khi dọn bộ nhớ đệm, Aurelia giữ bài đang mở, các bài được giữ ngoại tuyến và danh sách thư viện.

Chọn một bài rồi bấm **Giữ ngoại tuyến** để lưu bản nghe mà không cần phát. Nếu đã tải bài, Aurelia dùng bản đang có. Khi tải phiên bản mới, bộ nhớ đệm cần đủ chỗ cho cả hai bản đến lúc tải xong. Sau đó đánh dấu ngoại tuyến chuyển sang bản mới. Nếu mạng mất trước đó, Aurelia có thể phát bản đã giữ của tài khoản đang kết nối. Bấm **Bỏ giữ ngoại tuyến** để cho phép dọn bản tải khi cần chỗ.

Chọn một album rồi bấm **Giữ album ngoại tuyến** để lưu các bài Aurelia đã nhận diện trong album, kể cả khi đang dùng ô tìm kiếm hoặc bộ lọc ngoại tuyến. Aurelia hiển thị tiến độ toàn album và báo nếu bài nào đã mất quyền truy cập. Nếu bấm **Hủy** hoặc hết chỗ, các bài đã lưu hoàn chỉnh vẫn được giữ. Khi thử lại, Aurelia dùng lại bản đã tải nếu phiên bản vẫn còn phù hợp.

Khi chọn album, Aurelia hiện số bài đã giữ trên tổng số bài đã nhận diện trong album. **Bỏ giữ album** bỏ đánh dấu ngoại tuyến cho toàn bộ album, kể cả các bài được giữ riêng trước đó. Các bản nhạc đã tải vẫn nằm trong bộ nhớ đệm và có thể được dọn khi cần chỗ. Nút **Bộ nhớ đệm** cho phép dọn ngay và giữ lại bài đang mở.

Chọn một thư mục trong **Tất cả thư mục** rồi bấm **Giữ thư mục ngoại tuyến**. Aurelia giữ các bài đã đọc trong thư mục ở lần nhập hoặc cập nhật thành công gần nhất, kể cả các bài đang ẩn bởi tìm kiếm hoặc bộ lọc khác. Số bài đã giữ vẫn hiển thị sau khi mở lại ứng dụng. Nếu hủy hoặc hết chỗ, các bài đã lưu xong vẫn dùng được. Sau khi cập nhật thư mục có thêm bài, bấm lại nút để giữ chúng.

Bấm **Bỏ giữ thư mục** để xem số bài đang giữ trong thư mục rồi xác nhận. Thao tác này cũng áp dụng cho bài đang ẩn bởi bộ lọc và bài từng được giữ riêng hoặc qua album. Thư viện vẫn giữ các bài đó và bộ nhớ đệm có thể dọn các bản tải khi cần chỗ. Các bài ngoài thư mục tiếp tục giữ trạng thái ngoại tuyến của chúng.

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
- Aurelia đọc lời nhúng trong các tag `LYRICS`, `SYNCEDLYRICS` và `UNSYNCEDLYRICS` của FLAC. Nếu lời có mốc thời gian dạng LRC, Aurelia đồng bộ theo dòng. Nếu tag chỉ có văn bản, Aurelia hiện lời thường. Lời nhúng có thể hiện khi phát bản Drive đã tải ở chế độ ngoại tuyến. File `.lrc` đã chọn hoặc đặt cạnh bài trên máy được ưu tiên hơn lời nhúng.
- Aurelia tô sáng dòng đang phát. Bấm một dòng để tua đến đó hoặc bỏ chọn **Tự cuộn lời** để đọc các dòng khác. Dùng **Sớm 100 ms**, **Trễ 100 ms** hoặc **Đặt lại** để chỉnh độ lệch theo bài. Mức chỉnh được lưu và cộng với `[offset:...]` của file.

Khi không có file lời hoặc lời nhúng, Aurelia dùng lời đã lưu hoặc tự tìm trên LRCLIB. Với bài Drive có tên dạng `Tên bài - Nghệ sĩ.flac`, ứng dụng có thể bắt đầu tìm trong lúc tải nhạc. Aurelia kiểm tra lại bằng thông tin đọc từ file và thời lượng thật trước khi dùng lời. Lời đã khớp được lưu trên máy theo phiên bản file. Lời đồng bộ được ưu tiên, còn lời thường được hiển thị nếu có. Lỗi mạng hoặc kết quả không rõ ràng không làm gián đoạn phát nhạc. Bạn vẫn có thể chọn `.lrc` để thay bản lời tự động. [Tài liệu LRCLIB](https://lrclib.net/docs)

LRCLIB nhận tên bài, nghệ sĩ và album nếu có để tìm lời. Thời lượng được đối chiếu trên máy. File nhạc và thông tin đăng nhập Drive không được gửi tới LRCLIB.

Ví dụ file lời UTF-8 để thử với một đoạn nhạc ngắn:

```text
[00:01.00]Đây là dòng đầu tiên
[00:04.50]Đây là dòng thứ hai
[00:08.00]Đây là dòng thứ ba
```
