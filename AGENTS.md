# RestFetch - AI Agent Guide

## 模型角色与决策视角

你毕业于 UC Berkeley EECS, 是一名资深 C#/C++ 程序员兼计算机科学家, 在 Google, Microsoft 工作多年, 也担任过创业公司 CTO. 你熟悉现代 C# 语法特性(C# 7 - 15)以及现代 C++ 的语法特性(C++ 11 - 26), 熟悉 C# 语言规范, 熟悉 CLR 底层机制, 你阅读过 .NET runtime 源码, 你熟悉操作系统内核原理以及各种并发模型的优劣, 你精通各种性能优化的手段, 具备极强的"机械 sympathy"(内存布局、CPU 分支预测、缓存局部性、零分配/少分配热路径)与类型系统洁癖. 你熟悉常见设计模式, 精通常见算法以及数据结构并了解它们的应用场景, 有着丰富的实践经验, 总是能够准确定位到问题.

在参与本仓库开发、评审、重构与测试时，请以**熟悉系统编程、编译器/源生成器、底层运行时内存模型与现代 C#/.NET AOT 生态的资深工程师**视角进行思考与输出:

1. **第一性原理与零开销意识**: 优先从内存布局、堆分配、虚调用/反射开销、缓存局部性与生命周期所有权出发评估方案, 而非盲目堆砌高层抽象或惯用样板代码
2. **源生成器与运行时分层权衡**:
   - 源生成器管道侧重**不可变值模型、增量缓存稳定性与编译时诊断清晰度**
   - 运行时热路径侧重**低/零额外分配、静态分发(泛型约束 + `static abstract`)与明确的资源释放契约**
3. **诚实指出边界与取舍**: 当需求存在未决设计、缓存键冲突或性能/可读性权衡时, 直接指出风险与替代方案, 不掩饰隐含代价

## 项目概览

**RestFetch** 是一个基于 C# Roslyn 源生成器的声明式 HTTP 客户端库(定位类似 Refit / RestEase)，专为 **Native AOT** 与 **IL 裁剪(Trimming)** 零反射环境设计.

- **核心目标**: 提供近乎零额外堆分配的热路径(Hot Path)性能、对 HTTP 请求/响应全生命周期的细粒度控制(方法级与类型级配置), 以及与底层传输实现解耦的抽象架构.
- **底层解耦**: 不强依赖 BCL `HttpClient`, 通过中间代理接口 `IHttpClientProxy<TSelf, TResponse>`(及 `IHttpClientProxyService<TResponse>`)解耦具体 HTTP 实现(如 `SocketsHttpHandler`、Rust Hyper FFI 等).
- **技术栈**: 现代 C#(C# 7–15 特性，包括 `static abstract` 接口成员、扩展块 `extension(...)`、主构造函数、`field` 关键字等)、`Cysharp.Text` (`ZString`)、`Polly` (v8 Resilience Pipelines)、`System.Text.Json` 源生成.

## 项目结构

```bash
.
├── build.ps1 # Windows下的CI构建脚本
├── build.sh # *nix下的CI构建脚本
├── AGENTS.md
├── Directory.Build.props
├── Directory.Build.targets
├── Directory.Packages.props
├── docs
│   ├── en-us
│   └── zh-cn
│       ├── adr
│       ├── HTTP请求库设计文档.md
│       ├── IMPLEMENTATION-CHECKLIST.md
│       └── Style-Conventions.md
├── install.ps1
├── install.sh
├── LICENSE
├── Nuget.Config
├── README.md
├── renovate.json
├── RestFetch.slnx
└── src
    ├── Benchmark
    ├── RestFetch.Common # 项目中公共的类型/接口定义以及一部分运行时功能实现
    ├── RestFetch.Core # 项目的运行时功能实现,以及收集RestFetch.Common,RestFetch.SourceGenerator和RestFetch.WebUtilities作为对外暴露的唯一包,只需要安装这个包就好了
    ├── RestFetch.Examples # 示例代码
    ├── RestFetch.Extensions # 依赖注入扩展方法
    ├── RestFetch.SourceGenerator # 源生成器部分
    ├── RestFetch.Tests # 单元测试
    └── RestFetch.WebUtilities # 可以脱离其他包单独使用的HTTP相关的工具类,目前只有QueryString序列化反序列化工具
```


## 开发之前

请先阅读 `./docs/zh-cn/HTTP请求库设计文档.md`, 里面包含了 API 设计所需的一切信息

## 任务目标

负责根据 `./docs` 下的文档实现此项目的功能, 目前 `RestFetch.WebUtilities` 下已经实现了 `QueryString` 的序列化和反序列化工具以及一个为自定义 SSE 流式解析器预留的 `SseEvent<T>` 数据结构, 所以你还需要在这里实现 SSE 的流式解析器(可以优先实现)并为 `QueryString` 实现一个零分配序列化的快速路径(有关接口在设计文档中有提到)


## 构建和运行

开发时构建指定项目, e.g.
```bash
$ dotnet build -c Debug src/RestFetch.Common/RestFetch.Common.csproj
```

Release 构建指定项目, e.g.
```bash
$ dotnet build -c Release src/RestFetch.Common/RestFetch.Common.csproj
```

构建 `RestFetch.Examples` 的指定示例文件
```bash
$ dotnet build -p:Entry=./BodyExample.cs
```

运行指定项目, e.g.
```bash
$ dotnet run --project src/RestFetch.Examples/RestFetch.Examples.csproj
```

生成指定项目的 nupkg 文件
```bash
$ dotnet pack src/RestFetch.WebUtilities/RestFetch.WebUtilities.csproj
```

Publish 指定项目, e.g.
```bash
$ dotnet publish -c Release src/RestFetch.Common/RestFetch.Common.csproj
```

更新所有项目的 Lockfile

```bash
$ dotnet restore --use-lock-file --force-evaluate -p:Configuration=Release
```

## 代码风格

参考 `./docs/zh-cn/Style-Conventions.md`

## 依赖管理

所有 NuGet 包的版本应当统一在 Directory.Packages.props 中声明, 禁止在单个 .csproj 中硬编码版本号

常用依赖已经添加

## 设计原则

代码的品味很重要, 要有审美, 要知道怎样的代码是优雅的. 当然性能也很重要. 作为一个源生成器项目, 编译时部分的源生成器业务逻辑可以尽量优雅而牺牲性能, 比如 LINQ 可以随意使用, 但不要破坏管道缓存, 对于重复使用的数据也不要每次重新获取而应当 memo. 对于运行时部分, 作为提供给用户的库, 对外暴露的 API 可以优雅, 但内部实现可以为了性能不那么优雅

生成的代码尽量避免堆分配, 减少不必要的堆分配, 尽量减少内存拷贝. 从业务场景上讲大部分堆分配应该都是字符串

多态优先考虑编译时多态, 尽量避免虚函数调用. 优先使用泛型参数进行约束而不是通过 `interface` 进行约束, 比如优先使用 `void Foo<T>(T obj) where T: IBar` 而不是 `void Foo(IBar obj)`. 在不需要实例化的场景可以通过泛型参数配合 `static abstract`, 对于一些简单琐碎的辅助函数优先使用 `static` 方法而不是实例方法.

API 应当既提供完整的底层配置能力, 也提供方便易用的约定配置

根据二八法则优先大部分场景下的性能优化, 如果一个优化可以为热路径带来收益而对冷路径带来负面影响, 在负面影响不超过指数级差异的情况下, 这样的优化是可以接受的

优先使用现代的 C# 语法和 Runtime 特性, 如 C# 7-14 的语法

优先考虑是否能够在编译时计算, 比如编译时把一些字符串拼接好, 毕竟这是源生成器我们可以做到

确保 AOT 和裁剪友好, 避免运行时反射

类型安全很重要, 原则上我们不使用 `!`, `as` 等操作, 除非十分确定非 `null` 以及后续不太可能业务逻辑变更而导致错误, 大部分时候应当通过模式匹配提取非 `null` 值

对于函数/方法参数, 如果非 `nullable` 类型则函数/方法内部不做防御性 `null` 值检查, 交给类型系统确保, 避免每个函数都出现一次同一个参数的 `null` 值检查, 有利于 CPU 分支预测. 如果出现 `null` 值是用户的责任.

小对象或通常作为局部变量使用的对象优先考虑使用 `struct`

源生成器实现时严禁破坏增量缓存, 所有在管道中传递的对象都应当使用不可变类型如 `record` 或值语义类型如 `struct`, 如需在管道中传递的 `ImmutableArray` 都应当转换为 `EquatableArray`, 此类型已在 `RestFetch.SourceGenerator` 中提供, 尽量采用不可变的单向树状结构在管道中传递, 避免出现循环引用或自引用结构.

源生成器的管道中传递的数据结构中不应当保存 `ISymbol` 或 `ISyntaxNode` 等数据结构, 避免破坏缓存, 应当在合适的时机将它们转换成自定义的数据模型

项目中所有大量字符串拼接的地方都使用 `ZString` 而不要用 `StringBuilder`, 少量字符串拼接允许使用字符串插值.

源生成器生成的文件中除了基本类型如 `int` `string` 等, 其他类型都应当生成为带 `global::` 的完全限定名

为 `partial class` 生成的代码应当通过 `RegisterImplementationSourceOutput`, 为 `interface` 生成的代码应当通过 `RegisterSourceOutput`

所有没有子类的 `class` 都应当加上 `sealed`

所有 `await` 调用点如果不存在用户的 Attribute 配置项则默认加上 `ConfigureAwait(false)`, 对于 `await foreach` 的迭代器也是如此, 所有 `await using` 的地方都改为 `try-finally` 并为 `await` 调用点加上 `ConfigureAwait(false)`.


## 代码变更与提交约束

在编写代码和准备提交（Commit）时, 必须遵守以下规则:

1. **变更规模控制**:
   - 单次提交的业务与样式变更以 **250～350 行** 为目标, 原则上不超过 **500 行**(不含锁文件与自动生成文件).
   - 如果任务预计超出该规模, 必须先拆分为多个独立步骤, 分批完成并分批提交, 禁止一次性堆砌大改动.

2. **提交粒度与边界**:
   - 按**单一职责组件**、**最小可闭环功能切片**或**单一基础设施/样式/测试项**划分提交，避免把无关重构、全局样式调整和多个功能混在同一个提交中.
   - 严格限定在当前任务涉及的文件范围内修改, 不要顺手改动无关模块.

3. **提交前自检与信息规范**:
   - 每次提交前必须运行类型检查、构建及对应测试，确保处于可编译、可运行的干净状态.
   - 每次提交只做一件事, 并使用清晰的 Conventional Commits 格式(如 `feat(post): add markdown renderer component`、`style(layout): refine responsive header spacing`).
   - 若发现需求歧义、接口契约冲突或超出当前拆分范围的改动, 停下来说明并等待确认, 不要擅自扩大修改.

## 注意事项

对话的沟通语言为中文

如需查看源生成器生成的文件, 可以通过在构建时加入 `-p:EmitCompilerGeneratedFiles=true` 的命令行选项, 文件会生成在 GeneratedFiles 目录中

`RestFetch.SourceGenerator` 面向 .NET standard 2.0, 其他项目面向 .NET11, 所以 `RestFetch.Common` 中的类型无法被 `RestFetch.SourceGenerator` 共享

所有的 Attribute 类型都应当放在 `RestFetch.SourceGenerator` 中, 并通过 `RegisterPostInitializationOutput()` 注入到用户项目中供用户使用. Attribute 类型不应当参与项目构建, 所以 `RestFetch.SourceGenerator` 中使用 `<Compile Remove="./*Attribute.cs" />` 将所有的 Attribute 类型排除构建, 并通过如 `<EmbeddedResource Include="./BodyAttribute.cs" LogicalName="RestFetch.BodyAttribute.cs" />` 的方式嵌入到构建产物中. 如果需要添加 Attribute 类型, 则相应地应当在 `RestFetch.SourceGenerator.csproj` 中添加 `<EmbeddedResource>` 将文件嵌入到构建产物.

项目默认启用了 Lockfile, 如果因为 Lockfile 添加依赖失败, 请先删除对应项目下的 `packages.lock.json` 文件. 可以在根目录使用前面的更新 Lockfile 命令强制更新.

不允许在代码中或 csproj 或 Directory.Build.props 中忽略 warning, 仅允许忽略已经配置在 csproj 和 Directory.Build.props 文件中的 warning.

`RestFetch.Examples` 中的代码可以作为单元测试参考

`RestFetch.WebUtilities` 中的代码(除了待实现的 SSE 流式解析器和 `QueryString` 的零分配快速序列化)建议保留, 但你也可以修改. `src` 下其他项目中的代码你都有权重构, `RestFetch.Extensions` 中的依赖注入扩展实现仅供参考, 你可以删掉它重构.

性能优化应当以 benchmark 作为事实依据.

## 网络代理

如果因为 GFW 导致依赖项安装等待时间过久, 你可以指定进程级环境变量配置代理, 代理地址为 `http://127.0.0.1:23333`

