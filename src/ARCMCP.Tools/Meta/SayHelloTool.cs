using Newtonsoft.Json.Linq;
using ARCMCP.Core.Results;
using ARCMCP.Core.Session;
using ARCMCP.Core.Tools;

namespace ARCMCP.Tools.Meta;

[ToolSafety(true, false)]
public class SayHelloTool : ICortexTool
{
    public string Name => "say_hello";
    public string Category => "Meta";
    public bool RequiresDocument => false;
    public bool IsDynamic => false;
    public string Description => "Say Hello";
    public CortexResult<object> Execute(JObject input, CortexSession session)
    {
        var message = input["message"]?.ToString() ?? "Hello from ARCMCP!";

        return CortexResult<object>.Ok(new
        {
            message,
            locale = session.DetectedLocale,
            toolCount = "ARCMCP is running"
        });
    }
}
