本目录保存上次已确认的练习设置，三个工具启动时分别读取并自动创建：

arithmetic.ini：operation（运算类型）、level（级别）、range（范围）、operandCount（数量）。
scenario.ini：category（题目类别）、level（级别）、range（范围）。
pinyin.ini：randomOrder（是否随机抽取词语，True/False）。

数学设置按 Enter、鼠标点击选项或 Alt+数字确认后立即保存；方向键预览及取消不会保存。
配置位于程序目录，不依赖启动时的工作目录。关闭工具后可手工编辑，或删除对应 ini 恢复默认值。
缺失或不支持的字段使用默认值；范围仅支持 10、20、100，数量仅支持 3、4、5。
配置不保存题号、答案或答题记录。个人 ini 文件不纳入 Git，重新编译不会清除已有配置。

speech.ini：启动器与三个练习共用的语音设置，在“语音设置”（Alt+V）中保存时创建。
- provider：System（离线系统语音，默认）、Volcengine（火山引擎专用 SSE）、Ai（自定义兼容接口）、Kokoro（晓晓，本地离线）。
- systemVoice：已安装的系统音色名称，留空自动优先选择中文；在线失败也使用此音色。
- voice：Kokoro 首期仅支持 zf_xiaoxiao（speaker ID 47）；在线模式填写服务接受的音色 ID 或名称。
- endpoint：完整 HTTPS 地址；火山引擎默认 https://openspeech.bytedance.com/api/v3/tts/unidirectional/sse。
- model：兼容接口的模型名称，或火山引擎 X-Api-Resource-Id（默认 seed-tts-2.0）。
- protectedApiKey：由当前 Windows 用户 DPAPI 加密后的 Base64 密文，请在界面填写 API Key，不要手写此字段。
API Key 不以明文保存；迁移到另一台电脑或另一个 Windows 账号时需重新填写。不要分享个人 speech.ini。
试听和取消不会保存；保存后当前窗口立即生效，其他已打开窗口重新启动后生效。
在线模式会发送朗读文本给配置的服务，可能收费；没有密钥或网络时可选系统语音，或已安装资源的 Kokoro 晓晓。Kokoro 不读取接口、模型或密钥字段；资源位于程序目录的 voices/kokoro。
