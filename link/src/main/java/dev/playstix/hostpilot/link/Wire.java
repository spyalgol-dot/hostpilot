package dev.playstix.hostpilot.link;

import com.google.gson.JsonObject;
import com.google.gson.JsonParser;
import java.net.URI;
import java.net.http.HttpClient;
import java.net.http.WebSocket;
import java.time.Duration;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.CompletionStage;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.function.Consumer;

/** The WebSocket to the HostPilot app (JDK client, no extra libraries). Reconnects every 3 s while the app is away. */
final class Wire implements WebSocket.Listener {
	private static final int MAX_PENDING = 500;

	private final URI uri;
	private final Consumer<JsonObject> onMessage;
	private final HttpClient http = HttpClient.newHttpClient();
	private final ScheduledExecutorService retry = Executors.newSingleThreadScheduledExecutor(r -> {
		var t = new Thread(r, "hostpilot-link");
		t.setDaemon(true);
		return t;
	});
	private final StringBuilder partial = new StringBuilder();
	private final AtomicInteger pending = new AtomicInteger();
	private volatile WebSocket ws;
	private volatile boolean closed;
	private CompletableFuture<?> chain = CompletableFuture.completedFuture(null);

	Wire(String url, Consumer<JsonObject> onMessage) {
		this.uri = URI.create(url);
		this.onMessage = onMessage;
	}

	void start() {
		connect();
	}

	/** Runs a job on the link thread every few seconds while connected; stops with the wire. */
	void every(int seconds, Runnable job) {
		retry.scheduleAtFixedRate(() -> {
			if (ws == null) return;
			try {
				job.run();
			} catch (RuntimeException e) {
				Link.LOG.warn("HostPilot link job failed: {}", e.toString());
			}
		}, seconds, seconds, TimeUnit.SECONDS);
	}

	private void connect() {
		if (closed) return;
		http.newWebSocketBuilder().connectTimeout(Duration.ofSeconds(5)).buildAsync(uri, this)
			.whenComplete((w, e) -> {
				if (e != null) retry.schedule(this::connect, 3, TimeUnit.SECONDS);
			});
	}

	@Override
	public void onOpen(WebSocket w) {
		ws = w;
		Link.LOG.info("Connected to HostPilot.");
		Link.onConnected();
		w.request(1);
	}

	@Override
	public CompletionStage<?> onText(WebSocket w, CharSequence data, boolean last) {
		partial.append(data);
		if (last) {
			var text = partial.toString();
			partial.setLength(0);
			try {
				onMessage.accept(JsonParser.parseString(text).getAsJsonObject());
			} catch (RuntimeException e) {
				Link.LOG.warn("Bad message from HostPilot: {}", e.toString());
			}
		}
		w.request(1);
		return null;
	}

	@Override
	public CompletionStage<?> onClose(WebSocket w, int code, String reason) {
		lost();
		return null;
	}

	@Override
	public void onError(WebSocket w, Throwable error) {
		lost();
	}

	private void lost() {
		if (ws != null) Link.LOG.info("Lost the HostPilot connection; retrying.");
		ws = null;
		if (!closed) retry.schedule(this::connect, 3, TimeUnit.SECONDS);
	}

	boolean connected() {
		return ws != null;
	}

	/** Sends in order. If the app stops reading, live updates are dropped rather than piling up in memory. */
	synchronized void send(JsonObject msg) {
		var w = ws;
		if (w == null) return;
		var isReply = "reply".equals(msg.get("t").getAsString());
		if (!isReply && pending.get() > MAX_PENDING) return;
		var text = msg.toString();
		pending.incrementAndGet();
		chain = chain.handle((v, e) -> null)
			.thenCompose(v -> w.sendText(text, true))
			.whenComplete((v, e) -> pending.decrementAndGet());
	}

	void close() {
		closed = true;
		var w = ws;
		if (w != null) w.sendClose(WebSocket.NORMAL_CLOSURE, "server stopping");
		retry.shutdownNow();
	}
}
