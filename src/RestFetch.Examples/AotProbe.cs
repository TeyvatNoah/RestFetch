using System.Text.Json;
using System.Text.Json.Serialization;

namespace RestFetch.Examples;

// AOT 探针: 用来说明"不提供 JsonSerializerContext"在 JIT 与 AOT 下的不同结局。
// 用法: dotnet publish -c Release -r win-x64 -p:AotSmoke=true -p:MainClassFromEntry=AotProbe
[BaseAddress("http://127.0.0.1:5099")]
public sealed partial class NoContextApi: IRestFetchApi<NoContextApi> {
	// 刻意不写 [Response(JsonContext = ...)]: JIT 下走反射(合法选择), AOT 下反射被禁用, 应当给出可执行的错误。
	[Get("/user")]
	public partial Task<User> GetUser([Query] int id, CancellationToken cancellationToken = default);
}

[JsonSerializable(typeof(User))]
public sealed partial class ProbeJsonContext: JsonSerializerContext;

public static class AotProbe {
	public static async Task Main() {
		// 控制台默认代码页可能不是 UTF-8, 这里显式设置以正确显示中文异常信息
		Console.OutputEncoding = System.Text.Encoding.UTF8;
		Console.WriteLine($"IsDynamicCodeSupported={System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported}");
		Console.WriteLine($"IsReflectionEnabledByDefault={JsonSerializer.IsReflectionEnabledByDefault}");

		using var noContext = RestFetchService.For<NoContextApi>(new DemoProxy("http://127.0.0.1:5099")).Build();
		try {
			var user = await noContext.GetUser(1);
			Console.WriteLine($"NO-CONTEXT-OK -> {user?.Id}");
		} catch(Exception exception) {
			Console.WriteLine($"NO-CONTEXT-FAIL -> {exception.GetType().Name}: {exception.Message}");
		}
	}
}
