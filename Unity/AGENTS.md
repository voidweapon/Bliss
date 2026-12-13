# Instructions for AI Agents

## 项目仓库根 `Bliss`,本目录是子项目Unity的说明文档, 仅包含Unity相关的目录结构、构建约束和工作流说明。

## 启动与验证入口

从 `Unity/` 开始会话时，先读取根目录 `AGENTS.md` 和 `docs/agents/workflows/Bliss.AgentSessionStartup.md`。客户端编译、控制台、测试及 Player 构建按 `docs/agents/workflows/Bliss.UnityClientWorkflow.md` 选择入口；共享源码修改还需按 `docs/agents/workflows/Bliss.ServerValidationWorkflow.md` 验证服务器。以上路径均相对仓库根目录。

## 仓库结构
### 1. Base 程序集
 - 路径: 'Assets/Scripts/Base':
 - 用途: 框架的基础支持库
 - 内容: 数学库, 网络库，基础数据结构等
 - 特点: 不可热更新，不可热重载，稳定性高，基础支持代码

### 2. Core 程序集 
 - 路径: 'Assets/Scripts/Core':
 - 用途: 框架核心组件
 - 内容: 基础实体定义，事件系统等无关具体业务逻辑的核心组件
 - 特点: 不可热更新，不可热重载，稳定性高

### 3. Model 程序集 
 - 路径: 'Assets/Scripts/Model': 
 - 用途: 服务器和客户端公用的模型层
 - 内容: 实体定义, 配置数据, 共享逻辑
 - 特点: 可热更新，不可热重载，稳定性高

### 4. Logic 程序集 
 - 路径: 'Assets/Scripts/Logic':
 - 用途: 服务器和客户端公用的逻辑层
 - 内容: 业务逻辑实现
 - 特点: 可热更新，可热重载，高频变化，核心业务逻辑

### 5. ViewModel 程序集
 - 路径: 'Assets/Scripts/ViewModel':
 - 用途: 客户端专用的视图模型层
 - 内容: UI相关实体定义， 渲染相关实体定义，客户端专用组件
 - 特点: 可热更新，不可热重载，稳定性高，UI模块底层支持，渲染相关功能底层支持

### 6. ViewLogic 程序集
 - 路径: 'Assets/Scripts/ViewLogic':
 - 用途: 客户端专用的视图逻辑层
 - 内容: UI显示逻辑, 客户端显示逻辑
 - 特点: 可热更新，可热重载，高频变化，客户端显示业务逻辑

### 7.  Unity 程序集
 - 路径: 'Assets/Scripts/Unity':
 - 用途: 客户端专用的Unity代码
 - 内容: Unity脚本
 - 特点: 不可热更新，不可热重载，稳定性高

 ### 8.  Unity EditorTool 
 - 路径: 'Assets/Scripts/EditorTools/':
 - 用途: 客户端专用的Unity编辑器工具代码
 - 内容: Unity编辑器工具脚本
 - 特点: 不可热更新，不可热重载，只在Unity编辑器中使用


## 共享编码规范

Unity 与 Server 的新增、修改及审查代码统一遵循仓库根目录 `CODING_STANDARDS.md`，包括命名例外、注释、容器字段以及 Entity、System 与回调约定。该文档是两端共用规则的唯一来源；本文件保留 Unity 客户端结构与工作流说明。

# 每次做出决定时请务必检查代码是否符合上述规范，确保代码的可读性和维护性,执行完毕后再次检测查代码是否符合上述规范