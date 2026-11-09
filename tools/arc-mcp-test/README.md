# ARC MCP – script test (2026-11-09)

Các script dùng khi test ARC MCP 1.0.1 trên Revit 2027 với file mẫu Autodesk *Snowdon Towers Sample Architectural*.

## arcmcp-call.ps1

Client MCP tối giản gọi thẳng `ARCMCP.Server.exe` qua stdio. Dùng để test khi app AI chưa nạp `arc-mcp`.

Chạy bằng Windows PowerShell 5.1.

```powershell
# Liệt kê tool (lọc theo tên)
.\arcmcp-call.ps1 -Filter 'view|document'
# Xem schema tham số
.\arcmcp-call.ps1 -Schema -Filter '^send_code_to_revit$'
# Gọi tool
.\arcmcp-call.ps1 -Tool list_revit_documents
.\arcmcp-call.ps1 -Tool get_current_view_info
```

## revit-scripts/

Đây là code C# chạy qua tool `send_code_to_revit`. Mục đích là chỉnh view L2–L5 cho giống hệt view L1.

**Lưu ý:** element ID (L1 = 1350581, L2–L5 = 1350631/1350675/1350701/1350727) được ghi cứng theo file mẫu. Dùng cho file khác thì phải sửa lại ID.

| Script | Chế độ | Việc |
|---|---|---|
| `read-crop.cs` | readonly | Đọc crop box của L1–L5 |
| `copy-crop.cs` | auto | Chép vùng crop (X/Y) của L1 sang L2–L5 |
| `inspect-views.cs` | readonly | So template, view range, V/G (category ẩn), filter và grid 2D |
| `apply-l1-template-props.cs` | auto | Tạo template tạm từ L1, áp sang L2–L5, rồi xóa template tạm |
| `copy-grid-2d-manual.cs` | auto | Đặt đầu mút grid 2D theo L1 |
| `copy-grid-leaders.cs` | auto | Chép leader của bubble grid (đặt End trước, Elbow sau, mỗi lần một lệnh riêng) |
| `diag-grid-shape.cs` | readonly | So hình dạng grid (đường, bubble, leader) giữa các view |

## Ghi chú API Revit 2027 (đã kiểm chứng)

- Với nhóm view này, `DatumPlane.PropagateToViews` bị từ chối. Lý do: L2–L5 không nằm trong `GetPropagationViews(L1)`.
- `Leader.Anchor` chỉ đọc. Nếu đặt **chỉ Elbow** thì Anchor (vị trí bubble) đi theo. Nếu gán End trong cùng một lần `SetLeader` thì Revit trả bubble về chỗ cũ.
- `SetLeader(end, view, null)` ném lỗi.
- Trước khi đọc extent của grid trong một view, phải kiểm tra `CanBeVisibleInView(view)`.
