// Local test double, NOT DeepSeek. Used only to verify the HTTP/Unity success path without API credentials.
import http from 'node:http';

// 必须显式选择模拟模式，避免把固定回复误认为实际在线生成结果。
if (!process.argv.includes('--test-fixture')) throw new Error('Explicit --test-fixture is required.');
// 每个请求使用独立正文缓冲区，响应格式与网关解析器约定一致。
const server = http.createServer(async (request, response) => {
    try {
        let body = '';
        // 分块读取并限制正文长度，收齐后再解析请求结构。
        for await (const chunk of request) {
            body += chunk.toString('utf8');
            if (body.length > 65536) throw new Error('Request too large');
        }
        const payload = JSON.parse(body);
        // 只接收约定的对话路径和结构化输出模式。
        if (request.url !== '/chat/completions' || payload.thinking?.type !== 'disabled' ||
            payload.response_format?.type !== 'json_object') throw new Error('Unexpected model request');
        const context = JSON.parse(payload.messages.at(-1).content);
        let content;
        // 委托请求固定选用首个候选，便于核对客户端的目录匹配。
        if (Array.isArray(context.candidates)) {
            const candidate = context.candidates[0];
            if (!candidate?.id) throw new Error('Missing candidate');
            content = JSON.stringify({ candidateId: candidate.id, dialogue: '营地的储备还不充足，帮大家备些物资吧。彼此照应，才能在荒野里安稳住下。' });
        } else {
            // 对话请求根据火坑状态返回可重复核对的不同建议。
            if (!context.playerMessage || !context.context?.sessionId) throw new Error('Missing chat context');
            content = JSON.stringify({ reply: context.context.hasFirepit
                ? '火已经生起来了，木料还要留一些作夜里的储备。'
                : '营地还缺篝火，先备些石料；物资交付后仍要亲手搭建。' });
        }
        // 将业务正文包进模型接口的消息结构。
        response.writeHead(200, { 'Content-Type': 'application/json' });
        response.end(JSON.stringify({ choices: [{ message: { role: 'assistant', content } }] }));
        console.log(`[MODEL_FIXTURE_ONLY] requestId=${context.requestId} kind=${Array.isArray(context.candidates) ? 'quest' : 'chat'}`);
    } catch {
        // 统一返回输入错误，避免把格式问题误判为成功生成。
        response.writeHead(400, { 'Content-Type': 'application/json' });
        response.end(JSON.stringify({ error: 'invalid_fixture_request' }));
    }
});
// 仅在本机回环地址提供测试响应。
server.listen(5091, '127.0.0.1', () => console.log('[MODEL_FIXTURE_ONLY] http://127.0.0.1:5091 — no external model is called'));
