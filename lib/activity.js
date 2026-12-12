// Registry reads return detached projections. Do not retain agent objects, inputs or job output.
export function readActivity(ctx, turns, pending, gateway, collect) {
  const sessions = new Set(turns);
  const owners = new Set(turns);
  const jobs = new Set();
  let waitingRequests = pending;
  try {
    for (const agent of ctx.get?.("agents")?.list?.() ?? []) {
      if (!agent?.id) continue;
      owners.add(agent.id);
      if (agent.status === "running") sessions.add(agent.id);
    }
    const registry = ctx.get?.("jobs");
    if (registry?.list) {
      for (const session of ctx.get?.("sessions")?.list?.() ?? []) {
        if (session?.id) owners.add(session.id);
      }
      // Unowned jobs can appear in each owner's view. Count each id once.
      owners.add(undefined);
      for (const owner of owners) {
        for (const job of registry.list(owner)) {
          if ((job.status === "running" || job.status === "stopping") && !jobs.has(job.id)) {
            jobs.add(job.id);
            collect?.("job", job.owner, job.kind);
          }
        }
      }
    }
    const remote = gateway?.getPendingRemoteEvents?.() ?? [];
    const questions = remote.filter(item => item.event === "approval/request" || item.event === "user-questions/request");
    waitingRequests = Math.max(waitingRequests, questions.length);
    for (const item of questions) collect?.("remote", item.agentId, item.event);
    for (const id of sessions) collect?.("running", id);
  } catch {
    // During plugin reload the registry may have gone away. Continue counting observed turns.
    return { activeTurns: sessions.size, activeJobs: jobs.size, waitingRequests, partial: true };
  }
  return { activeTurns: sessions.size, activeJobs: jobs.size, waitingRequests, partial: false };
}
