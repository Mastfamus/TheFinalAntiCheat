// ============================================================================
//  THE FAC CHAT RELAY - Cloudflare Worker + ONE Durable Object (SQLite storage)
//
//  Talks the protocol of TheFACGlobalChatTransport.cs (GET only):
//    GET /send?t=<token>&m=<payload>&r=<nonce>   -> 200 "ok" | 400 | 429 (+ Retry-After)
//    GET /poll?since=<lastId>&r=<nonce>          -> "#<cursor>\n" then lines "<id>\t<token>\t<payload>\n"
//    GET /                                       -> "FAC chat relay online" (NOTE: open it in a browser to test the deploy)
//
//  The payload is opaque to this relay:
//    "e1." + base64url(IV | AES-256-CBC ciphertext | HMAC-SHA256)   second encryption layer made by the mod
//    "p1." + "<name>|<text>"                                       plain text (the mod's ChatKey is empty which also means no 2nd encryption layer)
//  so the relay never needs to read a message to carry it.
//
//  Why a Durable Object: chat needs ONE strictly ordered message counter. KV is eventually consistent (a write can take up to a minute to be visible),
//  a Durable Object is a single instance with transactional storage, so ids never repeat or go backwards.
//
//  Privacy of this relay:
//    * messages are kept in a ring of the newest KEEP_MESSAGES rows, older ones are deleted on every send( everything is saved locally inside the chat history)
//    * the client IP is hashed in the Worker before it goes anywhere and is only used for an in-memory rate limit window: it is never stored
//    * nothing is logged (no console.log of requests/IP addresses)
//
//  Poll cursor rule (the mod relies on it): the "#<cursor>" line is the id of the LAST message in this response. When more than MAX_POLL_LINES
//  messages are waiting, the client gets the oldest ones first and picks up the rest on its next poll: nothing is skipped.
// ============================================================================
import { DurableObject } from "cloudflare:workers";

const KEEP_MESSAGES = 200;          // ring size
const MAX_POLL_LINES = 17;          // the mod shows at most 15 lines per poll
const MAX_ENCRYPTED_CHARS = 1000;   // name (20) + text (120) in the worst case UTF-8 -> about 850 base64 characters
const MAX_PLAIN_CHARS = 400;

const WINDOW_MS = 60_000;
const LIMIT_PER_CLIENT = 30;        // sends per minute per (hashed) IP: a LAN party shares one IP, so this is generous
const LIMIT_PER_TOKEN = 20;         // sends per minute per chat token
const LIMIT_GLOBAL = 300;           // sends per minute for the whole room

const HEADERS = { "content-type": "text/plain; charset=utf-8", "cache-control": "no-store" };

function reply(body, status = 200, extra = {}) {
  return new Response(body, { status, headers: { ...HEADERS, ...extra } });
}

const CONTROL_CHARS = /[\u0000-\u001F\u007F\u2028\u2029]/;

// Only two payload shapes exist; everything else is refused before it touches storage
function validPayload(payload) {
  if (payload.startsWith("e1.")) {
    return payload.length <= MAX_ENCRYPTED_CHARS && /^e1\.[A-Za-z0-9_-]{80,}$/.test(payload);
  }
  if (payload.startsWith("p1.")) {
    return payload.length > 4 && payload.length <= MAX_PLAIN_CHARS && !CONTROL_CHARS.test(payload);
  }
  return false;
}

async function hashClient(ip) {
  const bytes = new TextEncoder().encode("fac-relay|" + ip);
  const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", bytes));
  let hex = "";
  for (let i = 0; i < 8; i++) hex += digest[i].toString(16).padStart(2, "0");
  return hex;
}

// ----------------------------------------------------------------------------
//  The Worker: validates the route and hands the request to the one room
// ----------------------------------------------------------------------------
export default {
  async fetch(request, env) {
    if (request.method !== "GET") return reply("method not allowed", 405);

    const url = new URL(request.url);
    if (url.pathname === "/") return reply("FAC chat relay online");
    if (url.pathname !== "/send" && url.pathname !== "/poll") return reply("not found", 404);

    const client = await hashClient(request.headers.get("cf-connecting-ip") || "unknown");
    const room = env.CHAT_ROOM.get(env.CHAT_ROOM.idFromName("main"));
    return room.fetch(new Request(request.url, { method: "GET", headers: { "x-fac-client": client } }));
  },
};

// ----------------------------------------------------------------------------
//  The room
// ----------------------------------------------------------------------------
export class ChatRoom extends DurableObject {
  constructor(ctx, env) {
    super(ctx, env);
    this.sql = ctx.storage.sql;
    this.sql.exec(
      `CREATE TABLE IF NOT EXISTS messages (
         id      INTEGER PRIMARY KEY AUTOINCREMENT,
         token   TEXT NOT NULL,
         payload TEXT NOT NULL
       )`
    );

    this.hits = new Map(); // rate-limit window, memory only (a restart simply forgets it)

    // optional: wrangler.toml [vars] BANNED_TOKENS = "ABC123,DEF456" -> their messages are swallowed without an error
    this.banned = new Set(
      String(env.BANNED_TOKENS || "")
        .toUpperCase()
        .split(",")
        .map((s) => s.trim())
        .filter(Boolean)
    );
  }

  async fetch(request) {
    const url = new URL(request.url);
    return url.pathname === "/send"
      ? this.send(url, request.headers.get("x-fac-client") || "unknown")
      : this.poll(url);
  }

    send(url, client) {
    const token = (url.searchParams.get("t") || "").trim().toUpperCase();
    const payload = url.searchParams.get("m") || "";

    if (!/^[A-Z0-9]{3,12}$/.test(token)) return reply("bad token", 400);
    if (!validPayload(payload)) return reply("bad payload", 400);
    if (this.banned.has(token)) {
      return url.searchParams.has("since") ? this.poll(url) : reply("ok");
    }

    const wait = this.rateLimit(client, token);
    if (wait > 0) return reply("slow down", 429, { "retry-after": String(wait) });

    this.sql.exec("INSERT INTO messages (token, payload) VALUES (?, ?)", token, payload);
    this.sql.exec("DELETE FROM messages WHERE id <= (SELECT MAX(id) FROM messages) - ?", KEEP_MESSAGES);

    // If the client passed ?since=..., piggypack the poll response onto this reply
    if (url.searchParams.has("since")) {
      return this.poll(url);
    }
    return reply("ok");
  }


    poll(url) {
    const head = Number(this.sql.exec("SELECT COALESCE(MAX(id), 0) AS head FROM messages").one().head);
    const since = Number(url.searchParams.get("since"));

    let effectiveSince = since;
    let limit = MAX_POLL_LINES;

    // First poll of a session (-1), invalid cursor, or wiped storage:
    // Catch up on the newest 50 messages so offline DMs & ACKs aren't missed.
    if (!Number.isFinite(since) || since < 0 || since > head) {
      effectiveSince = Math.max(0, head - 50);
      limit = 50;
    }

    const rows = this.sql
      .exec("SELECT id, token, payload FROM messages WHERE id > ? ORDER BY id ASC LIMIT ?", effectiveSince, limit)
      .toArray();

    const cursor = rows.length > 0 ? Number(rows[rows.length - 1].id) : head;
    let body = `#${cursor}\n`;
    for (const row of rows) body += `${row.id}\t${row.token}\t${row.payload}\n`;
    return reply(body);
  }


  // seconds the caller has to wait, or 0 when the send is allowed (and counted)
  rateLimit(client, token) {
    const now = Date.now();
    const rules = [
      ["c:" + client, LIMIT_PER_CLIENT],
      ["t:" + token, LIMIT_PER_TOKEN],
      ["all", LIMIT_GLOBAL],
    ];

    let wait = 0;
    for (const [key, limit] of rules) {
      const recent = (this.hits.get(key) || []).filter((t) => now - t < WINDOW_MS);
      this.hits.set(key, recent);
      if (recent.length >= limit) wait = Math.max(wait, Math.ceil((WINDOW_MS - (now - recent[0])) / 1000));
    }
    if (wait > 0) return wait;

    for (const [key] of rules) this.hits.get(key).push(now);

    if (this.hits.size > 500) {
      for (const [key, list] of this.hits) {
        if (list.length === 0 || now - list[list.length - 1] >= WINDOW_MS) this.hits.delete(key);
      }
    }
    return 0;
  }
}