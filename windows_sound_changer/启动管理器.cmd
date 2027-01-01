@echo off
rem 千恋＊万花 · Windows 系统音效管理器（双击启动图形界面，无黑窗）
rem 优先用装了 psutil / wmi / comtypes 的 Python（本机为 D:\Application\Python3148），找不到再用 PATH 里的 pythonw
set "PYW=D:\Application\Python3148\pythonw.exe"
if not exist "%PYW%" set "PYW=pythonw"
start "" "%PYW%" "%~dp0sound_manager.pyw"
