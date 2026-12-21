# ARC2026

A Revit 2022–2027 solution in two parts:

- **ARC MCP Revit** (`src/ARCMCP.*`): a Revit add-in that connects Revit to AI apps (Claude, ChatGPT, Grok, and others) over MCP. It is a fork of RevitCortex v1.0.50 (MIT, Luigi Dattilo; see `src/LICENSE-RevitCortex.txt`).
- **ARC2026** (`ARC2026/`): a modeless WPF + MVVM add-in template.

Add-in Revit 2022–2027 gồm hai phần: ARC MCP Revit (nối Revit với AI qua MCP) và template add-in modeless WPF + MVVM. Chi tiết bằng tiếng Việt ở các mục dưới đây.


Solution gồm 2 phần:

- **ARC MCP Revit** (`src/ARCMCP.*`): add-in nối Revit 2022–2027 với AI (Claude, ChatGPT, Grok…) qua MCP.
  Fork từ RevitCortex v1.0.50 (MIT, Luigi Dattilo; xem `src/LICENSE-RevitCortex.txt`).
- **ARC2026** (`ARC2026/`): template add-in modeless WPF + MVVM.

## ARC MCP Revit

| Project | Vai trò |
|---|---|
| `ARCMCP.Core` | settings, session, audit log, registry các file đang mở (`~/.arc-mcp/instances`) |
| `ARCMCP.Plugin` | add-in Revit: ribbon **ARC MCP Revit**, mỗi file Revit một server TCP riêng |
| `ARCMCP.Tools` | ~290 tool Revit (giống RevitCortex) |
| `ARCMCP.Server` | MCP server (stdio) cho app AI; lệnh `register` / `unregister` / `status` |
| `ARCMCP.Setup` | bộ cài 1 file `arc-mcp-revit-setup-<version>.exe` (tên lấy từ `AssemblyName` của project này, chỉ sửa ở đó) |
| `ARCMCP.Tests` | test (xUnit, chạy ở cấu hình Revit2026) |

Khác RevitCortex gốc (chạy song song được với RevitCortex):

- **Mỗi file Revit một port**: mở file là server tự bật, lấy port trống đầu tiên trong dải 8100–8199
  (đổi dải trong Settings). Port bận thì tự lấy port kế tiếp. Đóng file thì server của file đó tắt.
- **Mỗi phiên AI bám vào một file** (từ 1.0.4): file được chọn bằng `select_revit_document`, nếu không thì là file đang active lúc phiên gửi lệnh đầu tiên.
  Phiên không tự nhảy sang file khác khi người dùng bấm sang cửa sổ Revit khác hoặc mở thêm file. File đó đóng thì lệnh báo lỗi `RevitDocumentClosed`,
  không âm thầm chuyển sang file còn lại. `list_revit_documents` cho biết phiên đang bám file nào; `select_revit_document "auto"` để bám lại theo file đang active.
- **send_code_to_revit chạy ẩn**, không hộp thoại; vẫn ghi `~/.arc-mcp/audit.jsonl` và lưu script vào `~/.arc-mcp/scripts`.
- **Script tự quyết cách xử lý lỗi lúc commit** qua biến `failureHandling` (từ 1.0.3). Mặc định: xóa warning, gặp error thì rollback im lặng.
  - `failureHandling.ResolveErrors = true;`: Resolve bằng cách không xóa phần tử (vd. unjoin). Thêm `AllowDeleteElements = true` nếu cho phép xóa.
  - `failureHandling.Handler = (accessor, failure) => FailureAction.Resolve;`: quyết theo từng lỗi (`Resolve`, `Rollback`, `Delete`, `Keep`, `Handled`, `Default`).
  - `failureHandling.Attach(tx)`: dùng cùng chính sách cho transaction script tự mở.
  - Script tự đăng ký `app.FailuresProcessing` thì handler của nó được chạy trước khi ARC rollback.
- `transactionMode`: `auto` | `manual` (script tự mở/commit transaction) | `group` | `readonly`. Giá trị lạ bị từ chối, không còn âm thầm chạy như `auto`.
- Tên MCP `arc-mcp-revit` (từ 1.0.7; trước đó là `arc-mcp`), thư mục cấu hình `~/.arc-mcp` (không đổi), AddInId riêng, icon theo bộ nhận diện ARC HCM.
- **Đổi tên MCP trong một lần cài** (1.0.7): bước đăng ký của bộ cài thêm mục `arc-mcp-revit` và thay luôn mục `arc-mcp` cũ trong cấu hình của mọi app AI,
  nhưng chỉ khi mục cũ đó đúng là chạy `ARCMCP.Server.exe`; server khác (kể cả tên gần giống) không bị đụng tới, file nào sửa cũng có backup.
  Chương trình bọc do người dùng tự đặt trước server (ví dụ `HiddenLaunch.exe` để ẩn cửa sổ console trong Cursor) được giữ nguyên, chỉ đổi đường dẫn server.
  Tên tool trong app AI đổi thành `mcp__arc-mcp-revit__…`: quy tắc quyền hoặc prompt ghi tên cũ phải sửa theo.
- **Đăng ký app AI trên máy mới** (từ 1.0.6; bản 1.0.5 bỏ sót cả hai trường hợp đầu mà vẫn báo cài xong):
  - Claude Desktop: ghi `claude_desktop_config.json` vào mọi thư mục dữ liệu có thật của app:
    `%APPDATA%\Claude`, `%LOCALAPPDATA%\Claude-Data` (hoặc thư mục con của nó, nơi bản cài mới để dữ liệu),
    `%LOCALAPPDATA%\Packages\Claude_…\LocalCache\Roaming\Claude`. Xem `ARCMCP.Server/Registration/ClaudeDesktop.cs`.
  - Claude Code: ghi thẳng mục user-scope vào `~/.claude.json` khi máy không có lệnh `claude` (máy chỉ dùng app desktop).
  - `register --wait` chờ Claude Desktop đóng (app đang chạy sẽ ghi đè cấu hình); bộ cài cũng hỏi trước khi cài.
  - `register --if-changed` chạy ẩn mỗi lần mở Revit: không làm gì nếu bản server và danh sách app AI không đổi,
    nên app AI cài sau vẫn được đăng ký ở lần mở Revit kế tiếp.
  - `status`: báo cáo chỉ-đọc (app AI nào trỏ đúng server, add-in theo bản Revit, file Revit đang được phục vụ); không kết nối vào Revit.
  - `Dang-ky-lai-app-AI.cmd` và `Kiem-tra-ket-noi.cmd` được cài vào thư mục cài để người dùng bấm đúp.
- **Nhật ký audit không mất dòng** (từ 1.0.10): nhiều file Revit hoặc nhiều Revit ghi `audit.jsonl` cùng lúc thì lần lượt ghi; file đang bị chương trình khác giữ thì thử lại trong chốc lát, dòng chưa ghi được được giữ trong bộ nhớ và ghi cùng dòng kế tiếp.
- **Publisher** (từ 1.0.11): `ARC Ho Chi Minh Co., Ltd.`, khai báo MỘT chỗ ở `src/Directory.Build.props` (`<Company>`). Thuộc tính Company của mọi file build ra và cột Publisher trong danh sách Apps của Windows đều lấy từ đó; `VendorDescription` trong hai file `.addin` ghi cùng tên.
- **Nhật ký cài đặt** (từ 1.0.12): cài hoặc gỡ bằng cửa sổ cũng ghi `%TEMP%\arc-mcp-revit-setup.log` như khi chạy `/silent` (trước đó cửa sổ chỉ hiện kết quả, không ghi file). Không ghi được file thì bỏ qua dòng đó, không dừng việc cài.
- Hỗ trợ thêm **Revit 2022**. Revit 2027 cài vào `C:\Program Files\Autodesk\Revit\Addins\2027` (isolated context `ARCMCP_Isolated`).
- Bỏ phần tự kiểm tra cập nhật và nút gửi log về tác giả gốc.

Build bộ cài (cần Revit 2027 trên máy build vì bản 2027 compile theo API 27.2 đã cài). **Luôn build cả hai bộ:**

```powershell
.\installer\Build-AllEditions.ps1    # -> artifacts\arc-mcp-revit-setup-<version>.exe + artifacts\tmq-mcp-revit-setup-<version>.exe
```

Cách cài và các app AI được cấu hình tự động: xem `installer/README.txt`.

## Hai bộ từ một nguồn: ARC MCP Revit và TMQ MCP

Repo chỉ có **một** bộ mã nguồn (`src/`, `installer/`). Bộ TMQ MCP được sinh ra từ chính nguồn đó, nên sửa một lần là cả hai cùng nhận.

| Bộ | Định nghĩa | File cài | Tên MCP | Dữ liệu | Port mặc định |
|---|---|---|---|---|---|
| ARC MCP Revit | chính là `src/` | `arc-mcp-revit-setup-<ver>.exe` | `arc-mcp-revit` | `~/.arc-mcp` | 8100–8199 |
| TMQ MCP | `brands/TMQMCP/brand.json` + `overrides/` | `tmq-mcp-revit-setup-<ver>.exe` | `tmq-mcp-revit` | `~/.tmq-mcp` | 8200–8299 |

- Sửa lỗi hay thêm tính năng: chỉ sửa trong `src/`, rồi chạy `Build-AllEditions.ps1` (build + test từng bộ). Không phát hành lẻ một bộ.
- `installer/New-Edition.ps1 -Edition TMQMCP` chép nguồn ra thư mục tạm **ngoài repo**, đổi tên theo `brand.json`, chép đè các file trong `overrides/`
  (ví dụ icon riêng `IconFactory.Brand.cs`), rồi **dừng nếu còn sót tên bị cấm** trong nguồn đã sinh hoặc trong file đã build.
- Bộ TMQ không được mang bất kỳ tên nào của ARC: tên file, namespace, registry, thư mục cài, văn bản, icon, đường dẫn build.
- Hai bộ cài song song được trên cùng máy và cùng Revit: khác AddInId, tên assembly, registry, thư mục cài, thư mục dữ liệu, tên MCP và dải port.
- Icon: phần dùng chung ở `IconFactory.cs`; phần mang dấu hiệu riêng của từng bộ ở `IconFactory.Brand.cs`.
- Thêm một bộ mới: tạo `brands/<TÊN>/brand.json` (chép từ TMQMCP, đổi tên, GUID, dải port) và file icon trong `overrides/`.

## ARC2026 template

Revit add-in (modeless WPF + MVVM) cho Revit 2022, 2024, 2025, 2026, 2027.
Tạo từ template `Templates/ModelessWpfMvvm` của repo WpfControlLibrary202506.

### Cấu trúc

```
ARC2026.sln
ARC2026/
  ARC2026.csproj               1 project, build cho mọi bản Revit theo Configuration
  ARC2026.addin                manifest (AddInId riêng của ARC2026)
  App.cs                       IExternalApplication: tạo ribbon tab "ARC Tools" / panel "ARC2026"
  ShowWindowCommand.cs         IExternalCommand mở cửa sổ
  WindowManager.cs             giữ 1 cửa sổ modeless duy nhất
  MainWindow.xaml(.cs)         View
  MainViewModel.cs             ViewModel
  ViewModelBase.cs, RelayCommand.cs
  RevitEventService.cs         hàng đợi request + ExternalEvent
  RevitExternalEventHandler.cs nơi DUY NHẤT gọi Revit API
  RevitRequest.cs              loại request + kết quả
```

Cửa sổ modeless không gọi Revit API trực tiếp: ViewModel tạo `RevitRequest`, raise `ExternalEvent`,
và mọi thao tác với model chạy trong `RevitExternalEventHandler.Execute` (bọc trong `Transaction` khi sửa model).

### Bắt đầu viết tool

Tìm `TODO:` trong project và thay:

- `RevitRequest.cs` → thêm loại request
- `RevitExternalEventHandler.cs` → logic Revit
- `MainViewModel.cs` → property/command
- `MainWindow.xaml` → binding giao diện

### Build

Chọn Configuration trong Visual Studio (Revit2022 … Revit2027), hoặc dòng lệnh:

```powershell
dotnet build .\ARC2026.sln -c Revit2022
dotnet build .\ARC2026.sln -c Revit2024
dotnet build .\ARC2026.sln -c Revit2025
dotnet build .\ARC2026.sln -c Revit2026
dotnet build .\ARC2026.sln -c Revit2027
```

| Configuration | Target framework |
|---|---|
| Revit2022, Revit2024 | net48 |
| Revit2025, Revit2026, Revit2027 | net10.0-windows (cần .NET 10 SDK) |

Revit 2025 build theo bản **2025.5** (chạy trên .NET 10). Máy nào còn Revit 2025.0–2025.4 (.NET 8)
thì DLL này không load được; cần cập nhật Revit lên 2025.5.

Output: `ARC2026\bin\<Configuration>\ARC2026.dll`. Revit API lấy từ `C:\Program Files\Autodesk\Revit <version>\`.

Code giữ ở C# 7.3 (không dùng record, `init`, range…) để build được cho net48.

### Cài vào Revit

```
%AppData%\Autodesk\Revit\Addins\<version>\ARC2026.addin
%AppData%\Autodesk\Revit\Addins\<version>\ARC2026\ARC2026.dll
```

## License

MIT. ARC MCP Revit includes a fork of RevitCortex, also under the MIT License (copyright Luigi Dattilo; see `src/LICENSE-RevitCortex.txt`).
