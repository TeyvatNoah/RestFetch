# RestFetch 贡献者与构建发布指南

本文档面向 **RestFetch** 仓库贡献者与维护者，完整列出全部 12 个 C# 子项目与 2 个原生 Rust Crate 的**环境工具链要求（Requirements）**、**开发/调试/测试/打包命令与 MSBuild/Cargo 参数**，以及 **CI 与多平台 NuGet 发布流程**。

---

## 一、子项目总览与工具链分级

| 子项目 / Crate | 目标框架 / 语言 | 产物类型 | 是否发 NuGet | 核心依赖 | 工具链等级 |
|---|---|---|---|---|---|
| `src/RestFetch.WebUtilities` | `net11.0` | Class Library | ✅ | 独立零核心依赖 | Tier 1 |
| `src/RestFetch.Common` | `net11.0` | Class Library | ✅ | `WebUtilities`、`Polly` | Tier 1 |
| `src/RestFetch.SourceGenerator` | `netstandard2.0` | Roslyn Analyzer | ✅ | Roslyn（不引用 `Common`） | Tier 1 |
| `src/RestFetch.Core` | `net11.0` | 聚合主包 | ✅ | `Common` + `SourceGenerator` | Tier 1 |
| `src/RestFetch.Extensions` | `net11.0` | Class Library | ✅ | `Core`、DI / `HttpClientFactory` | Tier 1 |
| `src/RestFetch.OpenApi` | `net11.0` | 库 + MSBuild Task | ✅ | `Microsoft.OpenApi` v3 | Tier 1 |
| `src/RestFetch.OpenApi.Cli` | `net11.0` (AOT) | `DotnetTool` (`rfapi`) | ✅（6 包矩阵） | `OpenApi` | **Tier 2** |
| `native/restfetch-hyper` | Rust (`cdylib`) | 原生动态库 | 随 Hyper 打包 | `hyper 1.x`、`rustls 0.23` | **Tier 3** |
| `src/RestFetch.Transport.Hyper` | `net11.0` + 4-RID | Class Library | ✅（4-RID 单包） | `Common` + `restfetch_hyper` | **Tier 3** |
| `native/restfetch-impersonate` | Rust (`cdylib`) | 原生动态库 | 随 Impersonate 打包 | `wreq 6`、`wreq-util 3`、BoringSSL | **Tier 4** |
| `src/RestFetch.Transport.Impersonate` | `net11.0` + 4-RID | Class Library | ✅（4-RID 单包） | `Common` + `restfetch_impersonate` | **Tier 4** |
| `src/RestFetch.Tests` | `net11.0` | xUnit 测试 | — | 覆盖全部子项目（原生项标 `Native`） | Tier 1（全量需 Tier 4） |
| `src/RestFetch.Examples` | `net11.0` | 可执行示例 / AOT 冒烟 | — | `Core` | Tier 1（AOT 冒烟需 Tier 2） |
| `src/Benchmark` | `net11.0` | BenchmarkDotNet | — | `Core`、`WebUtilities`、`Transport.Hyper` | Tier 3 |

---

## 二、环境与工具链要求（Requirements）

### Tier 1：纯托管 .NET 子项目（所有贡献者必备）
- **.NET SDK**：`.NET 11.0.x`（启用了 C# 15 `union`、`extension(...)`、`<Features>runtime-async=on</Features>` 与预览特性）
- **Git**：支持 LF 行尾与符号链接；Windows 下不要覆盖 `build.sh` / `install.sh` 的可执行位（`100755`）

### Tier 2：Native AOT 发布与 `RestFetch.OpenApi.Cli`（`rfapi`）
在 Tier 1 基础上，Native AOT（`PublishAot=true`）需要当前平台的原生链接器：
- **Windows (`win-x64`)**：Visual Studio 2022/2026 **Desktop development with C++**（含 MSVC 链接器与 Windows SDK）
- **Linux (`linux-x64` / `linux-arm64`)**：
  ```bash
  sudo apt-get update && sudo apt-get install -y --no-install-recommends clang zlib1g-dev
  ```
- **macOS (`osx-arm64`)**：Xcode Command Line Tools（`xcode-select --install`）

### Tier 3：`RestFetch.Transport.Hyper`（纯 Rust + `rustls`）
在 Tier 1 基础上，只需：
- **Rust Stable 工具链**：`rustup` + `rustc` / `cargo`（Edition 2024）
- **零 C/C++/CMake/Perl/NASM 依赖**（TLS 使用 `rustls` + `ring`，解压使用纯 Rust `flate2` + `brotli-decompressor`）

### Tier 4：`RestFetch.Transport.Impersonate`（Rust `wreq` + BoringSSL）
在 Tier 3 基础上，编译内嵌 **BoringSSL**（`btls-sys` + `bindgen`）需要以下原生构建工具（**不需要 `go`**，因为仓库已关闭 `prefix-symbols`）：

| 平台 | 必需工具 | 安装参考 |
|---|---|---|
| **Windows (`win-x64`)** | MSVC C++ Build Tools、`cmake`、`perl`、`llvm`/`libclang`、`nasm` | `winget` / `choco install cmake strawberryperl llvm nasm` 或 MSYS2 `pacman`；需确保 `LIBCLANG_PATH` 指向含 `libclang.dll` 的目录（如 `C:\Program Files\LLVM\bin`） |
| **Linux (`linux-x64`)** | `build-essential`、`cmake`、`perl`、`clang`、`libclang-dev`、`nasm` | `sudo apt-get install -y build-essential cmake perl clang libclang-dev nasm` |
| **Linux (`linux-arm64`)** | `build-essential`、`cmake`、`perl`、`clang`、`libclang-dev`（无需 `nasm`） | `sudo apt-get install -y build-essential cmake perl clang libclang-dev` |
| **macOS (`osx-arm64`)** | Xcode CLT、`cmake`、`perl`（系统自带，无需 `nasm`） | `xcode-select --install && brew install cmake` |

> 若受网络环境限制导致 NuGet / Crates.io 下载缓慢，可临时设置进程级代理环境变量（如 `HTTPS_PROXY` / `HTTP_PROXY`）。

---

## 三、全局构建约定与常用参数

### 1. 依赖管理与 Lockfile（严格锁定模式）
- 全仓库启用 **NuGet 中央包管理（CPM）**：所有包版本号必须统一声明在 [Directory.Packages.props](./Directory.Packages.props)，禁止在单个 `.csproj` 中硬编码版本。
- 全仓库默认开启 `<RestoreLockedMode>true</RestoreLockedMode>` 与 `packages.lock.json`：
  - **新增/更新依赖或调整项目 `<Version>` 后**，必须在仓库根目录执行以下命令刷新全部锁文件：
    ```bash
    dotnet restore --use-lock-file --force-evaluate -p:Configuration=Release
    ```
  - **配置无关依赖约束**：`packages.lock.json` 按目标框架而非 `Configuration` 锁定依赖，因此会向还原图注入隐式包的属性（如 `RestFetch.OpenApi.Cli.csproj` 中的 `<PublishAot>` / `<PublishTrimmed>`）**必须声明在配置无关的 `<PropertyGroup>` 中**（仅 `publish`/`pack` 阶段触发 ILC，不影响 `Debug` 构建速度），否则默认 `Debug` 下执行 `dotnet restore` / `dotnet test` 会因缺少 `Microsoft.DotNet.ILCompiler` / `Microsoft.NET.ILLink.Tasks` 报 `NU1004`。
  - **本地执行跨 RID / Native AOT 打包时**，临时传入 `-p:RestoreLockedMode=false`；注意该操作可能会向本地 `packages.lock.json` 写入 RID 条目，**提交前务必用上述 `--force-evaluate` 命令还原锁文件**。

### 2. 解决方案全量构建与零警告门禁
- `Release` 配置在 [Directory.Build.props](./Directory.Build.props) 中强制开启 `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` 与 `<CodeAnalysisTreatWarningsAsErrors>true</CodeAnalysisTreatWarningsAsErrors>`，禁止随意追加 `<NoWarn>`。
- `RestFetch.Examples` 已默认将 `StartupObject` 设为 `RestFetch.Examples.Program`，直接构建或测试整个解决方案无需再手动传入 `-p:Entry`（Debug 与 Release 均支持锁定模式直接还原与构建）：
  ```bash
  # 验证锁定模式 restore + 全部 12 个项目 Release 0 警告构建
  dotnet restore -p:Configuration=Release
  dotnet build -c Release RestFetch.slnx --no-restore

  # Debug 全量构建与测试同样开箱可用
  dotnet restore RestFetch.slnx
  dotnet build -c Debug RestFetch.slnx --no-restore
  ```

### 3. 本地辅助脚本（`build.ps1` / `build.sh`）
封装 `dotnet publish`，CI 的 `lint.yml` 与 `release.yml` 调用 `bash ./build.sh`：

| 参数 | `build.ps1` | `build.sh` | 含义与透传属性 |
|---|---|---|---|
| 目标项目 | `-c <path.csproj>` | `-c <path.csproj>` | 指定待发布的 `.csproj`（默认当前目录） |
| Release 模式 | `-z`（switch） | `-z 1` | 切换 `-c Release`（默认 `Debug`） |
| 架构 | `-a x64\|arm64\|x86` | `-a <arch>` | 透传 `-p:Arch=<arch>` |
| RID | `-r <rid>` | `-r <rid>` | 透传 `-p:RID=<rid>` |
| 输出名 | `-e <name>` | `-e <name>` | 透传 `-p:ExeFile=<name>` |

```bash
# Linux / macOS
bash ./build.sh -z 1 -c src/RestFetch.Core/RestFetch.Core.csproj

# Windows (PowerShell)
./build.ps1 -z -c src/RestFetch.Core/RestFetch.Core.csproj
```

### 4. 源生成器本地注入与落盘调试
[Directory.Build.targets](./Directory.Build.targets) 会自动把本地构建出的 `RestFetch.SourceGenerator` DLL 注入所有引用了 `RestFetch.Core` 的项目：
- **查看生成代码**：命令行临时追加 `-p:EmitCompilerGeneratedFiles=true`，生成文件输出至 `GeneratedFiles/`（**切勿**在任何库项目的 `.csproj` 中常驻开启该项，否则在 `Debug` 落盘后切换到 `Release` 时，SDK 会清空 `$(CompilerGeneratedFilesOutputPath)` 导致默认 glob 重复编译落盘文件，引发 `CS0111` / `CS0757` / `RF0002`；若确需在可执行示例项目中落盘，必须使用字面量 `<Compile Remove="GeneratedFiles/**" />` 排除，而非仅依赖 `$(CompilerGeneratedFilesOutputPath)`）。
- **静态替换调试**（仅 `RestFetch.Examples`）：传入 `-p:UseStaticGeneratedFiles=true` 可跳过实时生成器并直接编译落盘文件。

---

## 四、各子项目开发、测试与打包命令

### 4.1 纯托管核心库（`WebUtilities` / `Common` / `SourceGenerator` / `Core` / `Extensions` / `OpenApi`）

```bash
# 单独构建（Debug / Release）
dotnet build -c Debug   src/RestFetch.Common/RestFetch.Common.csproj
dotnet build -c Release src/RestFetch.Core/RestFetch.Core.csproj

# 生成 NuGet 包（含 .snupkg 符号包，自动触发 EnablePackageValidation）
dotnet pack -c Release src/RestFetch.WebUtilities/RestFetch.WebUtilities.csproj
dotnet pack -c Release src/RestFetch.Common/RestFetch.Common.csproj
dotnet pack -c Release src/RestFetch.SourceGenerator/RestFetch.SourceGenerator.csproj
dotnet pack -c Release src/RestFetch.Extensions/RestFetch.Extensions.csproj
dotnet pack -c Release src/RestFetch.Core/RestFetch.Core.csproj
dotnet pack -c Release src/RestFetch.OpenApi/RestFetch.OpenApi.csproj
```

> **`RestFetch.SourceGenerator` 开发特别约定**：
> 1. 目标框架为 `netstandard2.0`，**不可**引用 `RestFetch.Common`；
> 2. 所有用户可见 Attribute 均放在 `src/RestFetch.SourceGenerator/*Attribute.cs`，不参与主编译（`<Compile Remove="./*Attribute.cs" />`），新增 Attribute 时必须在 `RestFetch.SourceGenerator.csproj` 中同步添加 `<EmbeddedResource Include="./XxxAttribute.cs" LogicalName="RestFetch.XxxAttribute.cs" />`；
> 3. 管道传递模型必须使用不可变 `record` / `struct` / `EquatableArray<T>`，严禁缓存 `ISymbol` / `SyntaxNode`。

### 4.2 `RestFetch.OpenApi.Cli`（`rfapi` Native AOT 工具）

```bash
# 本地开发直接运行
dotnet run --project src/RestFetch.OpenApi.Cli/RestFetch.OpenApi.Cli.csproj -- --help
dotnet run --project src/RestFetch.OpenApi.Cli/RestFetch.OpenApi.Cli.csproj -- generate -i ./openapi.yaml -o ./out -n MyApp.Clients

# 打包当前宿主 Native AOT RID 包 + 指针包（以 linux-x64 为例）
dotnet pack -c Release -p:RestoreLockedMode=false -o ./artifacts/nupkgs src/RestFetch.OpenApi.Cli/RestFetch.OpenApi.Cli.csproj
# 打包跨平台托管回退 'any' 包
dotnet pack -c Release -r any -p:RestoreLockedMode=false -o ./artifacts/nupkgs src/RestFetch.OpenApi.Cli/RestFetch.OpenApi.Cli.csproj
# 打包指定宿主 RID 包（需在对应 OS 宿主上执行，支持 win-x64 / osx-arm64 / linux-x64 / linux-arm64）
dotnet pack -c Release -r win-x64 -p:RestoreLockedMode=false -o ./artifacts/nupkgs src/RestFetch.OpenApi.Cli/RestFetch.OpenApi.Cli.csproj

# 本地 Feed 验证安装与原生 RID 命中
dotnet tool install RestFetch.OpenApi.Cli --add-source ./artifacts/nupkgs --tool-path ./tmp-tool
./tmp-tool/rfapi --version
```

> **NuGet 推包顺序铁律**：必须**先推全部 5 个 RID 子包**（`win-x64`、`osx-arm64`、`linux-x64`、`linux-arm64`、`any`），**最后推无 RID 的指针包**（`RestFetch.OpenApi.Cli.<version>.nupkg`），避免 NuGet 索引期出现 404。

### 4.3 `RestFetch.Transport.Hyper` 与 `native/restfetch-hyper`

| 参数 / 特性 | 默认值 | 说明 |
|---|---|---|
| Cargo default features | `bench-server` | 本地基准测试默认编译内嵌回环服务端；**CI 发布打包务必加 `--no-default-features`** 剔除测试服务端以减小体积 |
| `-p:BuildHyperNative=true` | `false` | 构建 C# 项目前自动触发 `cargo build --release` |
| `-p:HyperNativeArtifactsDir=<dir>` | `native/restfetch-hyper/artifacts/runtimes` | 多 RID 打包时查找 `{rid}/native/` 的暂存目录 |
| `-p:HyperRequireAllNativeRids=true` | `false` | `dotnet pack` 前强制断言全部 4 个 RID 动态库齐全，缺一即报错 |

```bash
# 1. 本地开发：先编译原生库（含 bench-server），C# 构建自动拷贝宿主原生库到输出目录
cargo build --release --manifest-path native/restfetch-hyper/Cargo.toml
dotnet build -c Release src/RestFetch.Transport.Hyper/RestFetch.Transport.Hyper.csproj

# 或单命令一键联动编译
dotnet build -c Release -p:BuildHyperNative=true src/RestFetch.Transport.Hyper/RestFetch.Transport.Hyper.csproj

# 2. 正式发布原生产物（剔除 bench-server）
cargo build --release --no-default-features --manifest-path native/restfetch-hyper/Cargo.toml

# 3. 4-RID 暂存齐全后的正式 NuGet 打包（期望 native/restfetch-hyper/artifacts/runtimes/{win-x64,linux-x64,linux-arm64,osx-arm64}/native/*）
dotnet pack -c Release -p:HyperRequireAllNativeRids=true -p:RestoreLockedMode=false -o ./artifacts/hyper src/RestFetch.Transport.Hyper/RestFetch.Transport.Hyper.csproj
```

### 4.4 `RestFetch.Transport.Impersonate` 与 `native/restfetch-impersonate`

| MSBuild 参数 | 默认值 | 说明 |
|---|---|---|
| `-p:BuildImpersonateNative=true` | `false` | 构建 C# 项目前自动触发 `cargo build --release` |
| `-p:ImpersonateNativeArtifactsDir=<dir>` | `native/restfetch-impersonate/artifacts/runtimes` | 多 RID 暂存目录 |
| `-p:ImpersonateRequireAllNativeRids=true` | `false` | `dotnet pack` 前强制校验全部 4 个 RID 原生库齐全 |

```bash
# 1. 编译 BoringSSL + wreq 原生动态库（Windows 若未自动找到 libclang 需设 LIBCLANG_PATH）
cargo build --release --manifest-path native/restfetch-impersonate/Cargo.toml
dotnet build -c Release src/RestFetch.Transport.Impersonate/RestFetch.Transport.Impersonate.csproj

# 或一键联动
dotnet build -c Release -p:BuildImpersonateNative=true src/RestFetch.Transport.Impersonate/RestFetch.Transport.Impersonate.csproj

# 2. 4-RID 正式打包
dotnet pack -c Release -p:ImpersonateRequireAllNativeRids=true -p:RestoreLockedMode=false -o ./artifacts/impersonate src/RestFetch.Transport.Impersonate/RestFetch.Transport.Impersonate.csproj
```

### 4.5 测试、示例与性能基准

#### 单元测试（`RestFetch.Tests`）
依赖 Rust 动态库的测试统一标注了 `[Trait("Category", "Native")]`，支持按需隔离运行（Debug 与 Release 均已支持锁定模式直接运行）：

```bash
# 纯托管测试（无需 Rust 工具链，当前 156 项；xUnit v3 MTP 模式需使用 --project）
dotnet test --project src/RestFetch.Tests/RestFetch.Tests.csproj -c Release --filter "Category!=Native"
dotnet test --project src/RestFetch.Tests/RestFetch.Tests.csproj -c Debug   --filter "Category!=Native"

# 全量测试（需先编译两个 Rust 原生库，当前 171 项，其中 15 项为 Native）
dotnet test --project src/RestFetch.Tests/RestFetch.Tests.csproj -c Release

# 定向运行单个模块测试
dotnet test --project src/RestFetch.Tests/RestFetch.Tests.csproj -c Release --filter "FullyQualifiedName~HyperTransportTests"
dotnet test --project src/RestFetch.Tests/RestFetch.Tests.csproj -c Release --filter "FullyQualifiedName~ImpersonateTransportTests"
dotnet test --project src/RestFetch.Tests/RestFetch.Tests.csproj -c Release --filter "FullyQualifiedName~OpenApi"
```

#### 示例项目与 Native AOT 冒烟（`RestFetch.Examples`）
`RestFetch.Examples` 默认入口为 `RestFetch.Examples.Program`（离线 `DemoProxy`，无需后端服务），并内置 `_TrackStartupObjectForIncrementalCompile` 目标跟踪 `StartupObject` 变化，因此连续切换 `-p:Entry` 时会自动增量重编，无需手动 `--no-incremental`：

```bash
# 运行默认离线示例（Program.cs）
dotnet run --project src/RestFetch.Examples/RestFetch.Examples.csproj

# 切换并运行指定示例文件（自动触发增量重编）
dotnet run -c Release -p:Entry=./AotProbe.cs --project src/RestFetch.Examples/RestFetch.Examples.csproj
dotnet run -c Release -p:Entry=./HttpClientProxyExample.cs --project src/RestFetch.Examples/RestFetch.Examples.csproj

# Native AOT + Full Trimming + 零反射冒烟验证（需 Tier 2 环境）
# 注意：不要传 -p:PublishAot=true（会传递到 netstandard2.0 源生成器报 NETSDK1207），请使用项目内开关 -p:AotSmoke=true
dotnet publish src/RestFetch.Examples/RestFetch.Examples.csproj -c Release -r win-x64 -p:Entry=./Program.cs -p:AotSmoke=true -p:RestoreLockedMode=false --self-contained -o ./artifacts/aot
```

#### 性能基准测试（`Benchmark`）
```bash
# 列出可用基准
dotnet run -c Release --project src/Benchmark/Benchmark.csproj -- --list flat

# 运行指定基准（例如 Hyper FFI vs SocketsHttpHandler，需先编译含 bench-server 的 restfetch-hyper）
dotnet run -c Release --project src/Benchmark/Benchmark.csproj -- --filter "*HyperTransport*" --job short
```

---

## 五、CI 流水线与正式发布流程

### 1. GitHub Actions Workflow 职责分工

| Workflow | 触发条件 | 覆盖范围 |
|---|---|---|
| [lint.yml](./.github/workflows/lint.yml) | `main` push / PR / 手动 | 增量路径过滤构建全部受影响项目 |
| [openapi-cli.yml](./.github/workflows/openapi-cli.yml) | `next`/`main` OpenAPI 路径变更 / 手动 | 纯托管测试（`Category!=Native`）+ 4 OS Native AOT 打包 + 4 OS `dotnet tool install` 实测（9 Job） |
| [hyper-transport.yml](./.github/workflows/hyper-transport.yml) | `next`/`main` Hyper 路径变更 / 手动 | 4 OS Rust 编译 + 4-RID 打包 Zip 校验 + 4 OS 端到端测试（9 Job） |
| [impersonate-transport.yml](./.github/workflows/impersonate-transport.yml) | `next`/`main` Impersonate 路径变更 / 手动 | 4 OS BoringSSL/wreq 编译 + 4-RID 打包 Zip 校验 + 4 OS 端到端含离线 `ClientHello` 测试（9 Job） |
| [release.yml](./.github/workflows/release.yml) | `v*` tag push / `workflow_dispatch` | 全部 9 个 NuGet 包的构建、多平台原生编译、打包校验、NuGet.org 发布，以及 `rfapi` 多平台独立二进制 GitHub Release 分发 |

### 2. `release.yml` 手动触发参数说明

| Input | 类型 | 默认值 | 说明 |
|---|---|---|---|
| `dry_run` | `boolean` | `true` | 为 `true` 时执行全部构建、多平台编译、打包与完整性校验，**跳过所有 `dotnet nuget push`** |
| `force_all` | `boolean` | `false` | 无视 `HEAD~1..HEAD` 路径过滤，强制全量打包/发布全部 9 个包 |
| `force_openapi_cli` | `boolean` | `false` | 单独强制触发 `RestFetch.OpenApi.Cli` 6 包矩阵 |
| `force_hyper_transport` | `boolean` | `false` | 单独强制触发 `RestFetch.Transport.Hyper` 4-RID 打包发布 |
| `force_impersonate_transport` | `boolean` | `false` | 单独强制触发 `RestFetch.Transport.Impersonate` 4-RID 打包发布 |
| `version_suffix` | `string` | `''` | 可选 SemVer 预发布后缀（如 `preview.1`），作用于 CLI 与两个原生传输包 |
| `release_tag` | `string` | `''` | 可选 GitHub Release 标签（如 `v0.3.1`），用于在 `workflow_dispatch`（且 `dry_run=false`）时将 `rfapi` 4 平台独立压缩包与 `rfapi-SHA256SUMS.txt` 上传至对应 GitHub Release；`v*` tag push 时自动使用推送的标签名 |

```bash
# 在 next 分支执行全量 9 包干跑验证（不推 NuGet）
gh workflow run release.yml --ref next -f dry_run=true -f force_all=true
```

### 3. 标准正式发版步骤
1. **统一版本号**：更新待发布 `.csproj` 的 `<Version>`（及原生 Crate 的 `Cargo.toml` 版本，如有变动）。
2. **刷新锁文件与本地回归**：
   ```bash
   dotnet restore --use-lock-file --force-evaluate -p:Configuration=Release
   cargo build --release --offline --manifest-path native/restfetch-hyper/Cargo.toml
   cargo build --release --offline --manifest-path native/restfetch-impersonate/Cargo.toml
   dotnet build -c Release RestFetch.slnx --no-restore
   dotnet test --project src/RestFetch.Tests/RestFetch.Tests.csproj -c Release --no-build
   ```
3. **Dry-Run 预检**：推送至 `next` 后，触发 `gh workflow run release.yml --ref next -f dry_run=true -f force_all=true` 确认全部 Job 全绿。
4. **正式发布**：将 `next` 合入 `main` 并推送 `v<X.Y.Z>` 标签（或在 `main` 上执行 `release.yml` 并设置 `dry_run=false` + `force_all=true`，前提已在 NuGet.org 配置 Trusted Publishing 策略并在仓库 Secrets 配置 `NUGET_USER`）。

---

## 六、代码风格、提交规范与 PR 自检清单

- **代码风格**：严格遵循 [docs/zh-cn/Style-Conventions.md](./docs/zh-cn/Style-Conventions.md)（Tab 缩进、无子类 `class` 加 `sealed`、`await` 默认 `.ConfigureAwait(false)`、禁止 `await using`、高频字符串拼接用 `ZString`、避免运行时反射与多余堆分配）。
- **提交粒度与格式**：
  - 采用 **Conventional Commits**（如 `feat(transport-hyper): ...`、`fix(ci): ...`、`docs: ...`）；
  - 单次提交聚焦单一职责，不含锁文件/自动生成文件的净变更建议控制在 **250–350 行**（原则不超过 **500 行**）。
- **PR 提交前自检**：
  - [ ] `dotnet restore RestFetch.slnx`（Debug）与 `dotnet restore -p:Configuration=Release` 锁定模式均无 `NU1004`
  - [ ] `dotnet build -c Release RestFetch.slnx --no-restore`（含 Debug 后切换 Release）0 警告 0 错误
  - [ ] `dotnet test --project src/RestFetch.Tests/RestFetch.Tests.csproj -c Release` 对应测试全部通过（若新增原生依赖测试已加 `[Trait("Category", "Native")]`）
  - [ ] 若改动了公开 API、选项或诊断码，已同步更新 [README.md](./README.md) / [README-zh.md](./README-zh.md)、[docs/zh-cn/API.md](./docs/zh-cn/API.md) / [docs/en-us/API.md](./docs/en-us/API.md) 与 [skills/restfetch/](./skills/restfetch/SKILL.md)
