/** One calm line when the real model is reached through a gateway (the API's model config names it): prompts leave the
 * machine through that company too. Nothing for the provider's own API or the scripted model. */
export function ProviderNote({ gateway }: { gateway?: string }) {
  if (!gateway) return null;
  return (
    <p className="m-0 mt-4 text-[13px] text-mute" data-testid="provider-note">
      Prompts pass through {gateway} before reaching the model.
    </p>
  );
}
