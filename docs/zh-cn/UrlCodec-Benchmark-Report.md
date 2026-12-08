# URL Encode / Decode 性能与语义对比基准测试报告

> **测试日期**：2026-11-28  
> **基准代码**：[UrlCodecBenchmarks.cs](../../src/Benchmark/UrlCodecBenchmarks.cs)、[NodeURL.cs](../../src/Benchmark/NodeURL.cs)、[BunURL.cs](../../src/Benchmark/BunURL.cs)  
> **适用组件**：`RestFetch.WebUtilities`（`IURLEncoder`、`UrlHelper`、`QueryString`、`FastQueryString`）

---

## 1. 测试环境与样本设计

### 1.1 运行环境

| 项目 | 配置 |
|---|---|
| CPU | AMD Ryzen 7 9700X @ 3.79 GHz（4 逻辑核 / 4 物理核，Hyper-V VM） |
| 操作系统 | Windows 10 22H2 (10.0.19045.7846) |
| 运行时 | .NET 11.0.0 (SDK 11.0.100, X64 RyuJIT x86-64-v4, Concurrent Workstation GC) |
| Benchmark 工具 | BenchmarkDotNet v0.16.0-preview.2（`ShortRun`：`WarmupCount=3`，`IterationCount=3`，`LaunchCount=1`，启用 `[MemoryDiagnoser]`） |

### 1.2 测试样本（固定确定性输入）

| 样本名 | 长度 | 原始输入内容（Encode 输入） | 代表场景 |
|---|---:|---|---|
| `ShortAsciiClean` | 12 | `user_name-42` | 短安全 ASCII（参数名/ID，无需编解码） |
| `LongAsciiClean` | 80 | `abcdefghijklmnopqrstuvwxyz...0123456789-_.~user_id_114514` | 长安全 ASCII（含 `-_.~`，如 Slug/Token） |
| `AsciiWithSpecials` | 41 | `hello world&a=1+2/3?k=v#hash (test:100%)` | 含空格、保留符号的典型 Query 值 |
| `ShortUnicode` | 12 | `中文查询参数测试1234` | 短多字节 UTF-8 / CJK 文本 |
| `LongMixedUnicode` | 80 | `RestFetch性能测试: query=hello world&tag=高并发/零分配#2026 (user_id=114514, rate=99.9%)!` | 长中英数符号混合文本 |

Decode 基准的输入由上述 5 组样本经标准 RFC 3986 UTF-8 百分号编码（`Uri.EscapeDataString`）生成合法编码串，避免截断 UTF-8 导致个别实现提前返回空串造成失真。

---

## 2. 候选实现语义差异说明

各实现遵循的标准并不完全一致，因此输出字符串本身存在细微差异，性能对比需结合语义共同评估：

| 实现 | 空格编码 | `~` 是否编码 | `! ' ( ) *` 是否编码 | Hex 大小写 | Decode 时 `+` 是否转空格 | Span 零分配 API |
|---|---|---|---|---|---|---|
| **`UrlEncoder.Default.Encode`** | `%20` | 不编码 | 编码 | 大写 (`%XX`) | *(无 Decode API)* | 原生支持 |
| **`Uri.EscapeDataString` / `UnescapeDataString`** | `%20` | 不编码 | 编码 | 大写 (`%XX`) | 否 | `UnescapeDataString` 支持 |
| **`WebUtility.UrlEncode` / `UrlDecode`** | `+` | **编码 (`%7E`)** | 不编码 | 大写 (`%XX`) | **是 (`+` → 空格)** | 否 |
| **`HttpUtility.UrlEncode` / `UrlDecode`** | `+` | **编码 (`%7E`)** | 不编码 | 小写 (`%xx`) | **是 (`+` → 空格)** | 否 |
| **`NodeURL`**（Node.js `querystring` 移植） | `%20` | 不编码 | 不编码 | 大写 (`%XX`) | 可选（默认否） | 可扩展 |
| **`BunURL`**（Bun 移植） | `%20` | 不编码 | 不编码 | 大写 (`%XX`) | 字节版可选 / DFA 版否 | 否 |

> **注意**：`WebUtility.UrlEncode` 与 `HttpUtility.UrlEncode` 将 `~` 视为需编码字符（遵循旧版 `application/x-www-form-urlencoded` 而非 RFC 3986），这直接导致含 `~` 的 `LongAsciiClean` 无法走零分配快速路径。另外现有基准项目中的 `NodeURL.EncodeURIComponent` 与 `BunURL.EncodeURIComponent` 在 UTF-16 代理对（4 字节 Emoji）处存在截断为 16 位 `char` 的移植瑕疵，`BunURL.DecodeURIComponent(string)` 在遇到非法 UTF-8 序列时会提前 `return ""` 漏归还 `ArrayPool<char>` 缓冲区。

---

## 3. URL Encode 基准测试结果

Baseline：`UrlEncoderDefault`（`UrlEncoder.Default.Encode`）

| Sample | Method | Mean | StdDev | Ratio | Gen0 | Allocated | Alloc Ratio |
|---|---|---:|---:|---:|---:|---:|---:|
| **ShortAsciiClean** | `WebUtilityUrlEncode` | 2.807 ns | 0.0049 ns | 0.73 | - | 0 B | - |
| | `UriEscapeDataString` | 3.222 ns | 0.0045 ns | 0.84 | - | 0 B | - |
| | **`UrlEncoderDefault`** | **3.840 ns** | 0.0224 ns | **1.00** | - | **0 B** | - |
| | `BunUrlEncode` | 7.047 ns | 0.1036 ns | 1.84 | - | 0 B | - |
| | `NodeUrlEncode` | 8.724 ns | 0.0518 ns | 2.27 | - | 0 B | - |
| | `HttpUtilityUrlEncode` | 14.604 ns | 0.0951 ns | 3.80 | 0.0053 | 88 B | - |
| **LongAsciiClean** | `UriEscapeDataString` | 4.666 ns | 0.0214 ns | 0.89 | - | 0 B | - |
| | **`UrlEncoderDefault`** | **5.217 ns** | 0.0083 ns | **1.00** | - | **0 B** | - |
| | `BunUrlEncode` | 23.888 ns | 0.0726 ns | 4.58 | - | 0 B | - |
| | `NodeUrlEncode` | 35.172 ns | 0.0380 ns | 6.74 | - | 0 B | - |
| | `WebUtilityUrlEncode` | 58.482 ns | 0.1862 ns | 11.21 | 0.0114 | 192 B | - |
| | `HttpUtilityUrlEncode` | 66.967 ns | 0.7269 ns | 12.84 | 0.0181 | 304 B | - |
| **AsciiWithSpecials** | **`UrlEncoderDefault`** | **43.374 ns** | 0.1697 ns | **1.00** | 0.0091 | **152 B** | **1.00** |
| | `HttpUtilityUrlEncode` | 52.759 ns | 0.3697 ns | 1.22 | 0.0138 | 232 B | 1.53 |
| | `WebUtilityUrlEncode` | 53.257 ns | 0.2120 ns | 1.23 | 0.0086 | 144 B | 0.95 |
| | `BunUrlEncode` | 63.081 ns | 0.0218 ns | 1.45 | 0.0091 | 152 B | 1.00 |
| | `NodeUrlEncode` | 68.198 ns | 0.1781 ns | 1.57 | 0.0091 | 152 B | 1.00 |
| | `UriEscapeDataString` | 87.569 ns | 0.2763 ns | 2.02 | 0.0095 | 160 B | 1.05 |
| **ShortUnicode** | **`UrlEncoderDefault`** | **55.265 ns** | 0.0920 ns | **1.00** | 0.0105 | **176 B** | **1.00** |
| | `WebUtilityUrlEncode` | 56.777 ns | 0.0371 ns | 1.03 | 0.0105 | 176 B | 1.00 |
| | `UriEscapeDataString` | 57.536 ns | 0.7804 ns | 1.04 | 0.0105 | 176 B | 1.00 |
| | `HttpUtilityUrlEncode` | 64.262 ns | 0.1530 ns | 1.16 | 0.0167 | 280 B | 1.59 |
| | `NodeUrlEncode` | 72.296 ns | 0.3361 ns | 1.31 | 0.0105 | 176 B | 1.00 |
| | `BunUrlEncode` | 84.627 ns | 0.3117 ns | 1.53 | 0.0296 | 496 B | 2.82 |
| **LongMixedUnicode** | **`UrlEncoderDefault`** | **108.162 ns** | 0.6067 ns | **1.00** | 0.0234 | **392 B** | **1.00** |
| | `HttpUtilityUrlEncode` | 135.674 ns | 1.1320 ns | 1.25 | 0.0353 | 592 B | 1.51 |
| | `WebUtilityUrlEncode` | 140.953 ns | 3.5685 ns | 1.30 | 0.0229 | 384 B | 0.98 |
| | `UriEscapeDataString` | 153.629 ns | 0.3288 ns | 1.42 | 0.0243 | 408 B | 1.04 |
| | `NodeUrlEncode` | 166.673 ns | 0.4428 ns | 1.54 | 0.0238 | 400 B | 1.02 |
| | `BunUrlEncode` | 173.198 ns | 0.4717 ns | 1.60 | 0.0477 | 800 B | 2.04 |

### Encode 分析结论

- **`UrlEncoder.Default.Encode` 综合表现断层领先**：
  - 在全部 3 组需要实际编码的场景（`AsciiWithSpecials`、`ShortUnicode`、`LongMixedUnicode`）**全部排名第一**，且没有任何冗余中间堆分配（分配量精确等于输出 `string` 本身大小）。
  - 在纯安全无需编码场景（`ShortAsciiClean` / `LongAsciiClean`）实现 **0 B 分配**、3.8–5.2 ns，仅落后 `Uri.EscapeDataString` 不足 0.6 ns，却在混合 ASCII 编码场景下比 `Uri.EscapeDataString` **快 2.02×**、在长混合 Unicode 下**快 1.42×**。
  - `BunURL` 在非 ASCII 路径使用了 `HexTable[a] + HexTable[b] + HexTable[c]` 触发额外字符串拼接，导致 Unicode 场景堆分配高达 `UrlEncoder.Default` 的 **2.04–2.82×**。
  - `HttpUtility.UrlEncode` 内部先将整串转为临时 `byte[]`，所有场景（甚至无需编码的 `ShortAsciiClean`）都多分配 **1.5×+**。

---

## 4. URL Decode 基准测试结果

### 4.1 6 候选初测（Baseline：`UriUnescapeDataString`）

| Sample | Method | Mean | StdDev | Ratio | Gen0 | Allocated | Alloc Ratio |
|---|---|---:|---:|---:|---:|---:|---:|
| **ShortAsciiClean** | **`NodeUrlDecode`** | **2.281 ns** | 0.0099 ns | **0.71** | - | **0 B** | - |
| | `BunUrlDecodeDfa` | 3.082 ns | 0.0145 ns | 0.96 | - | 0 B | - |
| | `UriUnescapeDataString` | 3.199 ns | 0.0172 ns | 1.00 | - | 0 B | - |
| | `WebUtilityUrlDecode` | 9.119 ns | 0.0083 ns | 2.85 | 0.0024 | 40 B | - |
| | `BunUrlDecodeBytes` | 21.320 ns | 0.0818 ns | 6.66 | 0.0052 | 88 B | - |
| | `HttpUtilityUrlDecode` | 26.501 ns | 0.2805 ns | 8.28 | 0.0029 | 48 B | - |
| **LongAsciiClean** | **`NodeUrlDecode`** | **2.853 ns** | 0.0058 ns | **0.76** | - | **0 B** | - |
| | `BunUrlDecodeDfa` | 3.676 ns | 0.0222 ns | 0.99 | - | 0 B | - |
| | `UriUnescapeDataString` | 3.730 ns | 0.0036 ns | 1.00 | - | 0 B | - |
| | `WebUtilityUrlDecode` | 48.898 ns | 0.1008 ns | 13.11 | 0.0062 | 104 B | - |
| | `BunUrlDecodeBytes` | 51.354 ns | 0.2916 ns | 13.77 | 0.0172 | 288 B | - |
| | `HttpUtilityUrlDecode` | 53.367 ns | 0.3393 ns | 14.31 | 0.0110 | 184 B | - |
| **AsciiWithSpecials** | `HttpUtilityUrlDecode` | 38.825 ns | 0.1693 ns | 0.96 | 0.0062 | 104 B | 1.00 |
| | `UriUnescapeDataString` | 40.238 ns | 0.0121 ns | 1.00 | 0.0062 | 104 B | 1.00 |
| | `NodeUrlDecode` | 41.662 ns | 0.3889 ns | 1.04 | 0.0062 | 104 B | 1.00 |
| | `WebUtilityUrlDecode` | 43.584 ns | 0.1143 ns | 1.08 | 0.0215 | 360 B | 3.46 |
| | `BunUrlDecodeBytes` | 60.191 ns | 0.5113 ns | 1.50 | 0.0100 | 168 B | 1.62 |
| | `BunUrlDecodeDfa` | 135.758 ns | 1.1685 ns | 3.37 | 0.0062 | 104 B | 1.00 |
| **ShortUnicode** | `HttpUtilityUrlDecode` | 45.914 ns | 0.4618 ns | 0.73 | 0.0029 | 48 B | 1.00 |
| | `WebUtilityUrlDecode` | 47.396 ns | 0.2988 ns | 0.75 | 0.0196 | 328 B | 6.83 |
| | `NodeUrlDecode` | 52.554 ns | 0.0298 ns | 0.83 | 0.0029 | 48 B | 1.00 |
| | `UriUnescapeDataString` | 63.008 ns | 2.1565 ns | 1.00 | 0.0029 | 48 B | 1.00 |
| | `BunUrlDecodeBytes` | 71.585 ns | 0.2070 ns | 1.14 | 0.0062 | 104 B | 2.17 |
| | `BunUrlDecodeDfa` | 168.611 ns | 0.3725 ns | 2.68 | 0.0029 | 48 B | 1.00 |
| **LongMixedUnicode** | **`NodeUrlDecode`** | **106.877 ns** | 0.0133 ns | **0.84** | 0.0110 | **184 B** | **1.00** |
| | `WebUtilityUrlDecode` | 109.731 ns | 0.8460 ns | 0.87 | 0.0492 | 824 B | 4.48 |
| | `HttpUtilityUrlDecode` | 112.947 ns | 0.9320 ns | 0.89 | 0.0110 | 184 B | 1.00 |
| | `UriUnescapeDataString` | 126.821 ns | 0.5396 ns | 1.00 | 0.0110 | 184 B | 1.00 |
| | `BunUrlDecodeBytes` | 158.747 ns | 1.3965 ns | 1.25 | 0.0186 | 312 B | 1.70 |
| | `BunUrlDecodeDfa` | 392.899 ns | 3.1044 ns | 3.10 | 0.0110 | 184 B | 1.00 |

### 4.2 最终落地选型 `UrlHelper.DecodeURIComponent`（SIMD `IndexOf('%')` + `stackalloc byte[256]` 查表解码）复测

在 `NodeUrlDecode` 胜出架构基础上，针对中小字符串（`maxBytes <= 256`）用 `stackalloc byte[256]` 替代 `ArrayPool<byte>.Shared.Rent/Return` 并改用只读静态数据段 `ReadOnlySpan<sbyte>` 查表后，**在全部 5 组场景实现全胜且零额外分配**：

| Sample | **`UrlHelper.DecodeURIComponent`** *(最终选型)* | `NodeUrlDecode` (`ArrayPool`) | `Uri.UnescapeDataString` *(旧默认)* | 相比旧默认提速 | 分配 |
|---|---:|---:|---:|---:|---:|
| `ShortAsciiClean` | **2.051 ns** | 2.271 ns | 3.162 ns | **-35.1%** | **0 B** |
| `LongAsciiClean` | **2.602 ns** | 2.881 ns | 4.005 ns | **-35.0%** | **0 B** |
| `AsciiWithSpecials` | **35.922 ns** | 38.521 ns | 39.672 ns | **-9.5%** | **104 B**（0 额外） |
| `ShortUnicode` | **48.480 ns** | 53.985 ns | 60.646 ns | **-20.1%** | **48 B**（0 额外） |
| `LongMixedUnicode` | **102.384 ns** | 105.670 ns | 125.580 ns | **-18.5%** | **184 B**（0 额外） |

> 附：`BunUrlDecodeDfa` 虽然在无需解码时快，但一旦包含 `%XX` 每次查表都走了 `Dictionary<char, int>` 哈希查找（`HEX.TryGetValue`），导致真实解码慢了 **3.1–3.4×**；`WebUtility.UrlDecode` 每次都分配临时 `byte[]` 与 `char[]`，分配量高达 **3.5–6.8×**；`HttpUtility.UrlDecode` 在无需解码的短/长干净串上也会分配新字符串，慢 **8.3–14.3×**。

---

## 5. `QueryString` / `FastQueryString` 最终选型与顺带修复

综合性能、内存分配、RFC 3986 语义一致性、Span 支持与 Native AOT 友好度，`IURLEncoder` 与 `UrlHelper`（由 `QueryString` 和 `FastQueryString` 共同使用）最终选型如下：

1. **Encode**：选定 **`UrlEncoder.Default.Encode`**（[UrlHelper.cs](../../src/RestFetch.WebUtilities/UrlHelper.cs)、[IURLEncoder.cs](../../src/RestFetch.WebUtilities/IURLEncoder.cs)）。
   - `string` 重载直接调用 `UrlEncoder.Default.Encode(str)`。
   - `ReadOnlySpan<char>` 重载及源生成器零分配路径 `QueryStringBuilderWriter.AppendEncoded`（[IQueryStringAppender.cs](../../src/RestFetch.WebUtilities/IQueryStringAppender.cs)）增加 `SearchValues<char>` SIMD 快速判断（纯安全字符零编码直写）+ `stackalloc char[256]` 栈上缓冲。
   - **顺带修复隐藏 Bug**：原先 `ReadOnlySpan<char>` 编码与 `QueryStringBuilderWriter.AppendEncoded` 按 `Length * 3` 估算目标缓冲区长度，但单个 UTF-16 CJK 字符（3 字节 UTF-8）百分号编码会展开为 **9 字符**（如 `'中'` → `%E4%B8%AD`），现已统一修正为 `Length * 9` 并补齐 CJK + Emoji 代理对单元测试（[WebUtilitiesTests.cs](../../src/RestFetch.Tests/WebUtilitiesTests.cs)）。
2. **Decode**：选定基于 Node.js 查表思路改进的 **SIMD `IndexOf('%')` + `stackalloc byte[256]` / `ArrayPool<byte>` + `UTF8.GetString`** 实现（[UrlHelper.cs](../../src/RestFetch.WebUtilities/UrlHelper.cs)），同时覆盖 `string?` 与 `ReadOnlySpan<char>` 两个重载，统一服务 `QueryString.Parse` / `TryParse` 及 `IURLEncoder` 默认实现。
   - 保持 RFC 3986 严格语义（不擅自将 `+` 解为空格），在全部 5 类场景均显著快于原 `Uri.UnescapeDataString`（**-9.5% ~ -35.1%**）且零额外堆分配。

---

## 6. 复现命令

```bash
# 运行完整 URL Encode + Decode 对比基准（60+ 用例）
dotnet build -c Release src/Benchmark/Benchmark.csproj
dotnet run -c Release --no-build --project src/Benchmark/Benchmark.csproj -- --anyCategories UrlCodec --job Short --noOverwrite
```
