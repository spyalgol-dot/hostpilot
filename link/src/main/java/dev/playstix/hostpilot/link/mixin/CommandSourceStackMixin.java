package dev.playstix.hostpilot.link.mixin;

import dev.playstix.hostpilot.link.Watch;
import net.minecraft.commands.CommandSourceStack;
import net.minecraft.network.chat.Component;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

/** "Hide owners' commands": skip vanilla's "[Steve: Gave 1 diamond…]" notice to other ops when an owner ran it. */
@Mixin(CommandSourceStack.class)
abstract class CommandSourceStackMixin {
	@Inject(method = "broadcastToAdmins", at = @At("HEAD"), cancellable = true)
	private void hostpilot$hide(Component message, CallbackInfo ci) {
		if (Watch.hideFromAdmins((CommandSourceStack) (Object) this)) ci.cancel();
	}
}
