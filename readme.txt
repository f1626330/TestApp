1. 将TestApp拷贝至C:\目录下（否则需变更数据库配置）；
2. 将Findy拷贝至C:\ProgramData目录下；
3. 使用VS2022打开.\global下的TestApp.sln编译整个解决方案；
4. 在VS2022中使用multiple startup projects调试程序（将TestApp.GUI和ConfigurationService设为启动项目），运行调试程序。