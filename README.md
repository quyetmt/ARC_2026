# ARC2026

Revit add-in (modeless WPF + MVVM) cho Revit 2022, 2024, 2025, 2026, 2027.
Tạo từ template `Templates/ModelessWpfMvvm` của repo WpfControlLibrary202506.

## Cấu trúc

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

## Bắt đầu viết tool

Tìm `TODO:` trong project và thay:

- `RevitRequest.cs` → thêm loại request
- `RevitExternalEventHandler.cs` → logic Revit
- `MainViewModel.cs` → property/command
- `MainWindow.xaml` → binding giao diện

## Build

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

## Cài vào Revit

```
%AppData%\Autodesk\Revit\Addins\<version>\ARC2026.addin
%AppData%\Autodesk\Revit\Addins\<version>\ARC2026\ARC2026.dll
```
