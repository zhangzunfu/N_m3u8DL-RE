N_m3u8DL-RE GUI（本地 Web 界面）
================================

一、启动
1. 先把整个 zip 解压到本地目录，不要直接在压缩包预览里双击运行。
2. 双击 N_m3u8DL-RE-Gui.exe。
   程序只监听 127.0.0.1 的端口（默认随机），并尝试用默认浏览器打开页面。
3. 若浏览器没有自动打开，打开启动日志查看“监听地址”，手动在浏览器访问即可。

二、常用参数
  --port 18123     指定端口；端口被占用时会自动回退到随机端口
  --no-browser     不自动打开浏览器
  --console        显示控制台窗口，直接观察启动过程（排查用）
  --log <路径>     指定启动日志文件路径

三、启动日志位置（按顺序尝试，取第一个可写的）
  1) --log 指定的路径
  2) exe 同目录下的 gui-startup.log
  3) %LOCALAPPDATA%\N_m3u8DL-RE\logs\gui-startup.log
  4) %TEMP%\N_m3u8DL-RE\gui-startup.log

四、外部依赖
  - 下载：ffmpeg（放在 PATH 中，或与 exe 同目录）
  - 解密：mp4decrypt 或 shaka-packager（按需）
  - MKV 混流：mkvmerge（按需）
  界面右上角会显示 ffmpeg 的检测结果。

五、说明
  - 单任务模式；界面支持简体中文 / 繁體中文 / English。
  - 启动失败时会弹窗提示，并把完整异常写入日志。
  - 双击完全无反应时：改用 N_m3u8DL-RE-Gui.exe --console 启动；
    若日志文件完全没有生成，通常是被安全软件拦截，或缺少运行时组件。
