# 汀五素材管理器 · 素材库服务

浏览器管理入口为 `/admin`，健康状态见 `/healthz`。管理页提供团队成员、权限、共享素材、回收站与存储状态管理。

## 本地开发

在仓库根目录用 .NET 10 运行以下命令。开发环境默认使用本机文件和 JSON，数据存放在项目下的 `App_Data`。仅首次创建开发管理员时需要开启初始化，密码请在本地提供。

```powershell
& {
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:DevelopmentBootstrap__Enabled = 'true'
    $env:DevelopmentBootstrap__TemporaryPassword = Read-Host '临时管理员密码' -MaskInput
    try {
        $global:LASTEXITCODE = $null
        dotnet run --no-launch-profile --project src/InternalAssetLibrary.Server --urls http://127.0.0.1:5019
        $code = $global:LASTEXITCODE
        if ($code -ne 0) { throw "启动失败，退出码 $code" }
    } finally {
        $env:DevelopmentBootstrap__TemporaryPassword = $null
        $env:DevelopmentBootstrap__Enabled = $null
        $env:ASPNETCORE_ENVIRONMENT = $null
    }
}
```

## 独立部署

从本版本源码根目录的 [部署示例](../../deployment/.env.example) 创建本机的 `deployment/.env`，填写管理员临时密码、监控令牌、对象存储的数字 AppId、地域、存储桶和访问凭据。首次创建管理员后关闭初始化并更改密码。请勿把实际配置提交至仓库。

使用当前版本的 [Compose 文件](../../deployment/compose.yaml)。[历史部署说明](../../docs/DEPLOYMENT.md) 中的 v1.2.0 检出步骤仅适用于旧版，部署 v3 时请跳过。已有服务升级前请先停写并保留可恢复的数据备份。
