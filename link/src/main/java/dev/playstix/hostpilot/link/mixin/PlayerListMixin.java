package dev.playstix.hostpilot.link.mixin;

import dev.playstix.hostpilot.link.Guard;
import java.net.SocketAddress;
import net.minecraft.network.chat.Component;
import net.minecraft.server.players.NameAndId;
import net.minecraft.server.players.PlayerList;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfoReturnable;

/** The same hook vanilla uses for bans and the whitelist: a non-null reason refuses the login. */
@Mixin(PlayerList.class)
abstract class PlayerListMixin {
	@Inject(method = "canPlayerLogin", at = @At("HEAD"), cancellable = true)
	private void hostpilot$guard(SocketAddress address, NameAndId id, CallbackInfoReturnable<Component> cir) {
		var reason = Guard.check(address, id);
		if (reason != null) cir.setReturnValue(reason);
	}
}
