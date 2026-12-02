# Aurelia

Aurelia là ứng dụng WinUI phát file FLAC và WAV trên máy. Chọn **Mở file trên máy** để bắt đầu phát. Nút **Tạm dừng** giữ vị trí đang nghe. Kéo thanh **Vị trí phát** hoặc chọn thanh và dùng phím mũi tên để tua.

## Chạy trên máy phát triển

Cần .NET 10 SDK x64, Windows 11 x64 được khuyến nghị, và công cụ WinUI. Nếu dùng Visual Studio, cài workload **WinUI application development** rồi mở `Aurelia.slnx`. Chạy `Aurelia.App` với kiến trúc x64. Với dòng lệnh PowerShell từ thư mục repo:

```powershell
dotnet --list-sdks
dotnet build .\Aurelia.slnx -p:Platform=x64
dotnet test .\Aurelia.Tests\Aurelia.Tests.csproj -p:Platform=x64
dotnet run --project .\Aurelia.App\Aurelia.App.csproj -p:Platform=x64
```

## Kiểm tra phát

1. Mở lần lượt một FLAC stereo 16 bit / 44,1 kHz và một FLAC stereo 24 bit / 96 kHz. Mở thêm một WAV PCM nếu có.
2. Nghe vài giây, tạm dừng và kiểm tra đồng hồ đứng yên. Tua lúc tạm dừng, tiếp tục phát rồi tua lần nữa. Khi hết bài, nút **Phát** bắt đầu lại từ đầu.
3. Đổi sang file thứ hai khi đang phát. Vị trí phải về đầu và thông số nguồn thay đổi theo file mới.

FLAC lấy thông số nguồn từ `STREAMINFO` và giải mã qua Media Foundation. Với WASAPI Shared, định dạng luồng có thể khác thông số nguồn, và Windows có thể chuyển đổi thêm theo cấu hình thiết bị. Giá trị vị trí dùng số byte đã render do WASAPI cung cấp, cộng vị trí bắt đầu sau lần tua gần nhất.

## Kết quả kiểm tra hiện tại

- Build x64 bằng .NET SDK 10.0.404 trên Windows 10 build 19045 và mở được cửa sổ Aurelia.
- 3 test tự động đạt. Kiểm tra riêng qua bộ phát WASAPI xác nhận phát, tạm dừng, tiếp tục và tua với FLAC stereo 16/44,1 và 24/96. Một đoạn PCM giải mã của mỗi file khớp mẫu WAV gốc. Kết quả này kiểm tra dữ liệu từ bộ giải mã trước WASAPI.

[Hướng dẫn WinUI 3](https://learn.microsoft.com/en-us/windows/apps/get-started/start-here?pivots=winui3-unpackaged-csharp&tabs=csharp%2Ccsharp-unpackaged) · [NAudio WasapiPlayer](https://github.com/naudio/NAudio/blob/main/Docs/WasapiPlayer.md)

## Thử chọn một FLAC từ Google Drive

1. Trong cùng một Google Cloud project, bật **Google Drive API** và **Google Picker API**. Thiết lập Google Auth platform. Nếu ứng dụng dùng chế độ **External / Testing**, thêm tài khoản thử vào **Audience → Test users**.
2. Trong **Clients**, tạo OAuth client loại **Desktop app**. Tải JSON và lưu thành `%LOCALAPPDATA%\Aurelia\google-oauth-desktop.json`. Tạo thư mục `Aurelia` tại đó nếu cần. Giữ file cấu hình ngoài repo.
3. Chạy Aurelia bằng .NET 10 SDK. Bản chạy thử dùng thêm ASP.NET Core 10 Runtime cho callback trên `127.0.0.1`. Runtime này có sẵn khi cài SDK.
4. Bấm **Thử chọn FLAC từ Google Drive**, tự đăng nhập và cấp quyền trong trình duyệt, rồi chọn một file `.flac`. Aurelia sẽ đọc thông tin file và tải thử toàn bộ dữ liệu. Khi tải thành công, ứng dụng hiện tên, dung lượng và thông số FLAC. Có thể bấm **Hủy** để dừng luồng thử.

Mốc này xác nhận quyền đọc và tải file đã chọn. Dữ liệu thử được đọc vào bộ đệm rồi bỏ, còn token chỉ dùng cho lần thử hiện tại. Phát bài từ Drive và thư viện lưu qua lần khởi động thuộc mốc tiếp theo.

[Google Picker cho ứng dụng desktop](https://developers.google.com/workspace/drive/picker/guides/desktop-mobile-picker) · [OAuth cho ứng dụng desktop](https://developers.google.com/identity/protocols/oauth2/native-app)
