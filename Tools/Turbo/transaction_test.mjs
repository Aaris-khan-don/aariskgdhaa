// Protocol tests use real SQLite queries and fresh object instances over the
// same database. They do not call Cloudflare or execute user jobs.
import assert from "node:assert/strict";
import {DatabaseSync} from "node:sqlite";
import worker, {TurboMachine} from "./worker.mjs";

const objects=new Map();
function object(name) {
  if (!objects.has(name)) {
    const db=new DatabaseSync(":memory:");
    const context={storage:{sql:{exec(query,...bindings){return db.prepare(query).all(...bindings);}},
      transactionSync(callback){db.exec("BEGIN IMMEDIATE");try{const value=callback();db.exec("COMMIT");return value;}catch(e){db.exec("ROLLBACK");throw e;}}}};
    objects.set(name,{db,context,instance:new TurboMachine(context,{})});
  }
  return objects.get(name);
}
const env={MACHINES:{idFromName:name=>name,get:name=>({fetch:(url,init)=>object(name).instance.fetch(new Request(url,init))})},
  AARIS_DEPLOY_OPERATION:"a".repeat(32),AARIS_SOURCE_SHA:"b".repeat(40)};
const oldToken="1".repeat(64),newToken="2".repeat(64),laterToken="3".repeat(64);
const tx="a".repeat(32),laterTx="b".repeat(32),machine="codespace-first";
const sha=async value=>Buffer.from(await crypto.subtle.digest("SHA-256",new TextEncoder().encode(value))).toString("hex");
async function request(machine,token,operation,payload={}) {
  const response=await worker.fetch(new Request("https://example.workers.dev/agent/"+machine+"/"+operation,
    {method:"POST",headers:{Authorization:"Bearer "+token,"Content-Type":"application/json"},body:JSON.stringify(payload)}),env);
  return {status:response.status,body:await response.json()};
}
async function transaction(machine,token,id,operation,extra={}) {
  return request(machine,token,"transaction",{transaction_id:id,operation,...extra});
}
async function prepare(machine,token,id) {
  const registry=object("registry").instance;
  const response=await registry.fetch(new Request("https://internal/internal/active"));
  const {active,revision}=await response.json();
  return object("machine:"+machine).instance.prepareGrant({machine,token,transaction_id:id,expected_active_revision:revision,previous_active:active});
}
async function probe(machine,token,id) {
  const challenge=await transaction(machine,token,id,"probe");
  assert.equal(challenge.status,200);
  const nonce=challenge.body.nonce;
  const result=await transaction(machine,token,id,"probe-result",{nonce,exit_code:0,output:"AARIS_TRANSACTION_PROBE="+nonce+"\n"});
  assert.equal(result.status,200);
  return nonce;
}
async function executeReservedProbe(machine,token,id,nonce) {
  const next=await request(machine,token,"next");
  assert.equal(next.status,200);
  assert.equal(next.body.job.id,"txn_probe_"+id);
  assert.equal(next.body.job.cwd,"/workspaces");
  assert.equal((await request(machine,token,"chunk",{id:next.body.job.id,seq:0,kind:"stdout",text:"AARIS_TRANSACTION_ACTIVE="+nonce+"\n"})).status,200);
  assert.equal((await request(machine,token,"done",{id:next.body.job.id,exit_code:0,error:""})).status,200);
}
function enqueue(machine,id) {
  object("machine:"+machine).context.storage.sql.exec("INSERT INTO commands(id,argv_json,cwd,max_seconds,expires_at,status) VALUES(?,?,?,?,unixepoch()+600,'queued')",
    id,'["pwd"]',"/workspaces/Unity-Game-Aris",30);
}

// A locally signed fixture proves the exact migrated trust tuple, without
// requesting any real GitHub token or contacting the previous repository.
const fixtureKeys=await crypto.subtle.generateKey({name:"RSASSA-PKCS1-v1_5",modulusLength:2048,
  publicExponent:new Uint8Array([1,0,1]),hash:"SHA-256"},true,["sign","verify"]);
const fixtureJwk={...await crypto.subtle.exportKey("jwk",fixtureKeys.publicKey),kid:"migration-fixture",alg:"RS256",use:"sig"};
const claims={iss:"https://token.actions.githubusercontent.com",aud:"aaris-turbo-bootstrap-v1",
  repository:"sundamunda299-rok/Unity-Game-Aris",repository_id:"1476186335",actor_id:"362433507",
  ref:"refs/heads/main",workflow_ref:"sundamunda299-rok/Unity-Game-Aris/.github/workflows/aaris-turbo-bootstrap.yml@refs/heads/main",
  event_name:"workflow_dispatch",iat:Math.floor(Date.now()/1000),exp:Math.floor(Date.now()/1000)+300};
const encoded=value=>Buffer.from(JSON.stringify(value)).toString("base64url");
async function signedFixture(payload) {
  const message=encoded({alg:"RS256",kid:"migration-fixture"})+"."+encoded(payload);
  const signature=await crypto.subtle.sign("RSASSA-PKCS1-v1_5",fixtureKeys.privateKey,new TextEncoder().encode(message));
  return message+"."+Buffer.from(signature).toString("base64url");
}
const originalFetch=globalThis.fetch;
globalThis.fetch=async url=>{
  if (url==="https://token.actions.githubusercontent.com/.well-known/openid-configuration")
    return Response.json({jwks_uri:"https://token.actions.githubusercontent.com/.well-known/jwks"});
  if (url==="https://token.actions.githubusercontent.com/.well-known/jwks") return Response.json({keys:[fixtureJwk]});
  throw Error("unexpected_external_request");
};
try {
  const bootstrap=async payload=>worker.fetch(new Request("https://example.workers.dev/bootstrap",{
    method:"POST",headers:{Authorization:"Bearer "+await signedFixture(payload)},
    body:JSON.stringify({machine:"migration-auth-fixture",mode:"prepare",transaction_id:"f".repeat(32),token:"7".repeat(64)})}),env);
  assert.equal((await bootstrap(claims)).status,200);
  for (const [field,value] of [["repository","sundamunda289-art/Unity-Game-Aris"],
      ["repository_id","1443109769"],["actor_id","353065137"],["event_name","issue_comment"],
      ["ref","refs/heads/other"],["workflow_ref","sundamunda299-rok/Unity-Game-Aris/.github/workflows/untrusted.yml@refs/heads/main"]]) {
    assert.equal((await bootstrap({...claims,[field]:value})).status,401,field);
  }
} finally {
  globalThis.fetch=originalFetch;
}

// Broker-only nonce proof touches storage but creates no machine or command.
env.BROKER_PROBE_HASH=await sha("9".repeat(64));
env.WATCH_TOKEN_HASH=await sha("8".repeat(64));
const brokerProbe=async token=>worker.fetch(new Request("https://example.workers.dev/broker/check",{
  method:"POST",headers:{Authorization:"Bearer "+token},body:JSON.stringify({nonce:"c".repeat(32)})}),env);
assert.equal((await brokerProbe("8".repeat(64))).status,401);
let response=await brokerProbe("9".repeat(64));
assert.equal(response.status,200);
let body=await response.json();
assert.equal(body.nonce,"c".repeat(32));assert.equal(body.storage_ready,true);
assert.equal(body.transaction_protocol,1);assert.equal(body.source_sha,env.AARIS_SOURCE_SHA);
assert.equal(object("registry").instance.setting("broker_probe"),null);
assert.equal((await worker.fetch(new Request("https://example.workers.dev/watch/api",{headers:{Authorization:"Bearer "+"9".repeat(64)}}),env)).status,401);

// A valid old grant and its in-flight job survive candidate preparation.
response=await object("machine:"+machine).instance.fetch(new Request("https://internal/internal/grant",{
  method:"POST",body:JSON.stringify({token:oldToken})}));
assert.equal(response.status,200);
enqueue(machine,"old_job");
assert.equal((await request(machine,oldToken,"next")).body.job.id,"old_job");
response=await prepare(machine,newToken,tx);body=await response.json();
assert.equal(body.state,"prepared");assert.equal(body.generation,1);
assert.equal((await request(machine,oldToken,"ping")).status,200);
assert.equal((await request(machine,newToken,"next")).status,401);
assert.equal((await request(machine,newToken,"ping")).status,401);
assert.equal((await prepare(machine,laterToken,tx)).status,409);
assert.equal((await prepare(machine,newToken,tx)).status,200);
assert.equal((await prepare(machine,laterToken,laterTx)).status,409);
assert.equal((await transaction(machine,newToken,tx,"commit")).status,409);
let nonce=await probe(machine,newToken,tx);
assert.equal((await transaction(machine,newToken,tx,"begin-cutover")).body.running_jobs,1);
assert.equal((await request(machine,oldToken,"next")).body.job,null);
assert.equal((await transaction(machine,newToken,tx,"commit")).status,409);
assert.equal((await request(machine,oldToken,"done",{id:"old_job",exit_code:0})).status,200);

// Object restart does not lose the prepared transaction or its old grant.
const first=object("machine:"+machine);
first.instance=new TurboMachine(first.context,{});
assert.equal((await transaction(machine,newToken,tx,"status")).body.state,"draining");
assert.equal((await request(machine,oldToken,"ping")).status,200);
enqueue(machine,"ordinary_job");
assert.equal((await transaction(machine,newToken,tx,"commit")).body.state,"committed");
assert.equal((await transaction(machine,newToken,tx,"commit")).body.generation,1);
assert.equal((await request(machine,oldToken,"next")).status,401);
assert.equal((await request(machine,newToken,"ping")).status,200);
await executeReservedProbe(machine,newToken,tx,nonce);
let status=await transaction(machine,newToken,tx,"status");
assert.equal(status.body.state,"ready");assert.equal(status.body.selected,true);
assert.equal((await request(machine,newToken,"next")).body.job.id,"ordinary_job");
await request(machine,newToken,"done",{id:"ordinary_job",exit_code:0});

// Candidate abort after drain unpauses the active grant without rotating it.
assert.equal((await prepare(machine,laterToken,laterTx)).status,200);
await probe(machine,laterToken,laterTx);
await transaction(machine,laterToken,laterTx,"begin-cutover");
assert.equal((await transaction(machine,laterToken,laterTx,"abort")).body.state,"aborted");
assert.equal((await request(machine,newToken,"ping")).status,200);
assert.equal((await request(machine,laterToken,"next")).status,401);
assert.equal(object("machine:"+machine).instance.setting("dispatch_pause"),"");

// Another machine becomes selected only after its real nonce queue succeeds.
const second="codespace-second",secondToken="4".repeat(64),secondTx="d".repeat(32);
enqueue(machine,"cross_machine_running");
assert.equal((await request(machine,newToken,"next")).body.job.id,"cross_machine_running");
enqueue(machine,"lost_completion");
assert.equal((await request(machine,newToken,"next")).body.job.id,"lost_completion");
const oldSql=object("machine:"+machine).context.storage.sql;
oldSql.exec("UPDATE commands SET started_at=unixepoch()-9000 WHERE id='lost_completion'");
assert.equal((await prepare(second,secondToken,secondTx)).status,200);
nonce=await probe(second,secondToken,secondTx);
assert.equal((await transaction(second,secondToken,secondTx,"begin-cutover")).body.running_jobs,2);
assert.equal((await transaction(second,secondToken,secondTx,"commit")).status,409);
const drain=(await transaction(second,secondToken,secondTx,"status")).body;
assert.deepEqual(drain.drain_source,{machine,generation:1,transaction_id:tx});
const fence={transaction_id:secondTx,generation:1,operation:"inspect-offline-drain"};
const inspect=(await request(machine,newToken,"control",fence)).body;
assert.deepEqual(inspect.claims.map(c=>c.id),["lost_completion"]);
const settle={...fence,operation:"settle-offline-drain",claims:inspect.claims,provider_state:"Shutdown"};
for (const [token,body,code] of [[secondToken,settle,401],[newToken,{...settle,generation:2},409],
    [newToken,{...settle,transaction_id:laterTx},409],[newToken,{...settle,claims:[]},409],
    [newToken,{...settle,provider_state:"Available"},409]]) {
  assert.equal((await request(machine,token,"control",body)).status,code);
}
assert.equal((await request(machine,newToken,"control",settle)).status,200);
assert.equal((await request(machine,newToken,"control",settle)).status,409);
const retired=oldSql.exec("SELECT status,exit_code,error FROM commands WHERE id='lost_completion'")[0];
assert.deepEqual({...retired},{status:"failed",exit_code:null,error:"agent_lease_expired"});
assert.equal((await transaction(second,secondToken,secondTx,"commit")).status,409);
object("machine:"+machine).context.storage.sql.exec("UPDATE commands SET started_at=unixepoch()-1000 WHERE id='cross_machine_running'");
assert.equal((await transaction(second,secondToken,secondTx,"status")).body.expired_running_jobs,1);
assert.equal(object("machine:"+machine).context.storage.sql.exec("SELECT status FROM commands WHERE id='cross_machine_running'")[0].status,"running");
object("machine:"+machine).context.storage.sql.exec("UPDATE commands SET started_at=unixepoch() WHERE id='cross_machine_running'");
enqueue(machine,"retained_old_queue");
// A request that read the registry before handoff must still hit the old DO's
// generation-bound pause. It cannot take another ordinary command.
const stale=await object("machine:"+machine).instance.fetch(new Request("https://internal/agent/next",{
  method:"POST",headers:{Authorization:"Bearer "+newToken,"x-aaris-dispatch-allowed":"1","x-aaris-active-generation":"1"},body:"{}"}));
assert.equal((await stale.json()).job,null);
assert.equal((await request(machine,newToken,"done",{id:"cross_machine_running",exit_code:0})).status,200);
await transaction(second,secondToken,secondTx,"commit");
await request(second,secondToken,"ping");
await executeReservedProbe(second,secondToken,secondTx,nonce);
assert.equal((await transaction(second,secondToken,secondTx,"status")).body.selected,true);
assert.equal((await request(machine,newToken,"next")).body.job,null);
await request(machine,newToken,"ping");
assert.equal((await transaction(second,secondToken,secondTx,"status")).body.selected,true);

// Rollback restores the prior registry target without consuming old queued work.
await transaction(second,secondToken,secondTx,"rollback-prepare");
assert.equal((await transaction(second,secondToken,secondTx,"rollback")).body.state,"rolled_back");
assert.equal((await request(second,secondToken,"next")).status,401);
assert.equal((await request(machine,newToken,"next")).body.job.id,"retained_old_queue");
await request(machine,newToken,"done",{id:"retained_old_queue",exit_code:0});

// Legacy bootstrap must not revoke a still-valid modern/legacy active token.
assert.equal((await object("machine:"+machine).instance.fetch(new Request("https://internal/internal/grant",{
  method:"POST",body:JSON.stringify({token:laterToken})}))).status,409);
console.log("AARIS_TRANSACTION_PROTOCOL_PASS: pending isolation, idempotency, drain, nonce queue, abort, restart, target pin, rollback, broker-only proof");

function resetFixtures() {
  for (const value of objects.values()) value.db.close();
  objects.clear();
}
async function detachFixture() {
  resetFixtures();
  const previous="detach-previous",candidate="detach-candidate",previousTx="1".repeat(32),candidateTx="2".repeat(32);
  await prepare(previous,oldToken,previousTx);
  const firstNonce=await probe(previous,oldToken,previousTx);
  await transaction(previous,oldToken,previousTx,"begin-cutover");
  await transaction(previous,oldToken,previousTx,"commit");
  await executeReservedProbe(previous,oldToken,previousTx,firstNonce);
  enqueue(previous,"unconfirmed_job");
  assert.equal((await request(previous,oldToken,"next")).body.job.id,"unconfirmed_job");
  enqueue(previous,"never_claimed");
  const prior=object("machine:"+previous),now=Math.floor(Date.now()/1000);
  prior.instance.putSetting("last_seen",now-1000);
  prior.context.storage.sql.exec("UPDATE commands SET started_at=? WHERE id='unconfirmed_job'",now-1000);
  await prepare(candidate,newToken,candidateTx);
  const candidateNonce=await probe(candidate,newToken,candidateTx);
  await transaction(candidate,newToken,candidateTx,"begin-cutover");
  const inspect=()=>transaction(candidate,newToken,candidateTx,"inspect-detach");
  const detach=snapshot=>transaction(candidate,newToken,candidateTx,"detach-stale",{confirmation:"retain_outcome_unknown",snapshot});
  return {previous,candidate,previousTx,candidateTx,candidateNonce,prior,now,inspect,detach};
}
let fixture=await detachFixture();
let inspected=await fixture.inspect();
assert.equal(inspected.status,200);assert.equal(inspected.body.eligible,true);
assert.equal(inspected.body.snapshot.claims[0].id,"unconfirmed_job");
assert.equal(inspected.body.snapshot.queued_count,1);
assert.equal((await transaction(fixture.candidate,oldToken,fixture.candidateTx,"inspect-detach")).status,401);
// Inspection does not retire, settle, unpause or publish a target.
assert.equal(fixture.prior.instance.runningCount(),1);
assert.equal(fixture.prior.instance.detachReceipt(fixture.candidateTx),null);
assert.equal(object("registry").instance.setting("detach_reservation"),null);
assert.equal((await transaction(fixture.candidate,newToken,fixture.candidateTx,"commit")).status,409);
const candidateBeforeExpiry=object("machine:"+fixture.candidate).instance.transactionRecord();
object("machine:"+fixture.candidate).instance.putSetting("agent_transaction",JSON.stringify({...candidateBeforeExpiry,deadline:fixture.now-1}));
assert.equal((await fixture.inspect()).body.reason,"CANDIDATE_NOT_DRAINING");
assert.equal(object("machine:"+fixture.candidate).instance.transactionRecord().state,"draining");
object("machine:"+fixture.candidate).instance.putSetting("agent_transaction",JSON.stringify(candidateBeforeExpiry));
for (const [key,value,reason] of [["last_seen",fixture.now,"PREVIOUS_AGENT_NOT_STALE"],
    ["agent_generation",2,"DRAIN_FENCE_CHANGED"]]) {
  const saved=fixture.prior.instance.setting(key);
  fixture.prior.instance.putSetting(key,value);
  assert.equal((await fixture.inspect()).body.reason,reason);
  fixture.prior.instance.putSetting(key,saved);
}
for (const start of [fixture.now,null]) {
  fixture.prior.context.storage.sql.exec("UPDATE commands SET started_at=? WHERE id='unconfirmed_job'",start);
  assert.equal((await fixture.inspect()).body.reason,"RUNNING_JOB_NOT_EXPIRED");
}
fixture.prior.context.storage.sql.exec("UPDATE commands SET started_at=? WHERE id='unconfirmed_job'",fixture.now-1000);
const priorRevision=object("registry").instance.setting("active_revision");
object("registry").instance.putSetting("active_revision",Number(priorRevision)+1);
assert.equal((await fixture.inspect()).body.reason,"ACTIVE_TARGET_CHANGED");
object("registry").instance.putSetting("active_revision",priorRevision);
const savedSnapshot=inspected.body.snapshot;
assert.equal((await fixture.detach({...savedSnapshot,candidate:{...savedSnapshot.candidate,generation:2}})).status,409);
enqueue(fixture.previous,"queue_changed");
assert.equal((await fixture.detach(savedSnapshot)).status,409);
fixture.prior.context.storage.sql.exec("DELETE FROM commands WHERE id='queue_changed'");
assert.equal((await fixture.detach({...savedSnapshot,snapshot_sha256:"f".repeat(64)})).status,409);
assert.equal((await transaction(fixture.candidate,newToken,fixture.candidateTx,"detach-stale",{snapshot:savedSnapshot})).status,409);
assert.equal(fixture.prior.instance.runningCount(),1);

// A new heartbeat arriving after inspection refuses the write and releases
// only this failed reservation/intent, leaving the old job untouched.
const getBeforeFreshRace=env.MACHINES.get;
env.MACHINES.get=name=>{
  const original=getBeforeFreshRace(name);
  return {fetch:async(url,init)=>{
    if (name==="machine:"+fixture.previous && String(url).endsWith("/internal/detach-retire"))
      fixture.prior.instance.putSetting("last_seen",fixture.now);
    return original.fetch(url,init);
  }};
};
try {assert.equal((await fixture.detach(savedSnapshot)).status,409);}
finally {env.MACHINES.get=getBeforeFreshRace;}
assert.equal(object("registry").instance.setting("detach_reservation"),null);
assert.equal(object("machine:"+fixture.candidate).instance.transactionRecord().detach_intent,undefined);
assert.equal(fixture.prior.instance.runningCount(),1);
fixture.prior.instance.putSetting("last_seen",fixture.now-1000);

// Lose the accepted retirement response. The exact immutable receipt and
// registry reservation recover without a new job, generation or old credential.
const realGet=env.MACHINES.get;
let lostRetirement=false;
env.MACHINES.get=name=>{
  const original=realGet(name);
  return {fetch:async(url,init)=>{
    const reply=await original.fetch(url,init);
    if (!lostRetirement && name==="machine:"+fixture.previous && String(url).endsWith("/internal/detach-retire") && reply.ok) {
      lostRetirement=true;throw Error("simulated_lost_retirement_reply");
    }
    return reply;
  }};
};
try {await assert.rejects(fixture.detach(savedSnapshot),/simulated_lost_retirement_reply/);}
finally {env.MACHINES.get=realGet;}
assert.equal(fixture.prior.instance.runningCount(),0);
assert.equal((await transaction(fixture.candidate,newToken,fixture.candidateTx,"abort")).status,409);
assert.equal((await transaction(fixture.candidate,newToken,fixture.candidateTx,"commit")).status,409);
const candidateRecord=object("machine:"+fixture.candidate).instance.transactionRecord();
assert.ok(candidateRecord.detach_intent);
const rival=await object("registry").instance.fetch(new Request("https://internal/internal/active",{method:"POST",
  body:JSON.stringify({machine:"rival-machine",transaction_id:"f".repeat(32),generation:1,expected_revision:Number(priorRevision)})}));
assert.equal(rival.status,409);
const rollbackRace=await object("registry").instance.fetch(new Request("https://internal/internal/restore-active",{method:"POST",
  body:JSON.stringify({machine:fixture.previous,transaction_id:fixture.previousTx,generation:1,previous:null})}));
assert.equal(rollbackRace.status,409);
let detached=await fixture.detach(savedSnapshot);
assert.equal(detached.status,200);assert.equal(detached.body.replayed,true);
assert.equal(detached.body.receipt.outcome,"outcome_unknown");
assert.equal(detached.body.receipt.unknown_jobs,1);
assert.equal(detached.body.receipt.abandoned_queued_jobs,1);
const originalArchive=fixture.prior.context.storage.sql.exec("SELECT original_json FROM detached_commands WHERE command_id='unconfirmed_job'")[0].original_json;
assert.equal(JSON.parse(originalArchive).status,"running");
assert.deepEqual({...fixture.prior.context.storage.sql.exec("SELECT status,exit_code,finished_at FROM commands WHERE id='unconfirmed_job'")[0]},
  {status:"outcome_unknown",exit_code:null,finished_at:null});
assert.equal(fixture.prior.context.storage.sql.exec("SELECT status FROM commands WHERE id='never_claimed'")[0].status,"abandoned_queued");
// The permanent fence survives object restart and ordinary temporary-pause loss.
fixture.prior.context.storage.sql.exec("DELETE FROM config WHERE key IN ('handoff_pause','dispatch_pause')");
fixture.prior.instance=new TurboMachine(fixture.prior.context,{});
assert.equal((await request(fixture.previous,oldToken,"next")).body.job,null);
for (const operation of ["rollback-prepare","rollback","abort","commit"])
  assert.equal((await transaction(fixture.previous,oldToken,fixture.previousTx,operation)).status,409);
assert.equal((await request(fixture.previous,oldToken,"ping")).body.retired,true);
assert.equal(fixture.prior.instance.setting("last_seen"),String(fixture.now-1000));
assert.equal((await object("machine:"+fixture.previous).instance.fetch(new Request("https://internal/internal/grant",{
  method:"POST",body:JSON.stringify({token:laterToken})}))).status,409);
assert.equal((await transaction(fixture.candidate,newToken,fixture.candidateTx,"commit")).status,200);
await executeReservedProbe(fixture.candidate,newToken,fixture.candidateTx,fixture.candidateNonce);
assert.equal((await transaction(fixture.candidate,newToken,fixture.candidateTx,"status")).body.selected,true);
assert.equal((await fixture.detach(savedSnapshot)).body.replayed,true);
for (const operation of ["rollback-prepare","rollback"])
  assert.equal((await transaction(fixture.previous,oldToken,fixture.previousTx,operation)).status,409);
assert.equal(fixture.prior.instance.setting("agent_generation"),"1");

// A scoped, fixed pwd probe proves a fresh child/output/result round trip.
const terminalId="terminal_probe_"+"a".repeat(32);
const terminalProbe=id=>transaction(fixture.candidate,newToken,fixture.candidateTx,"terminal-probe",{probe_id:id});
assert.equal((await terminalProbe(terminalId)).body.probe.status,"queued");
assert.equal((await terminalProbe(terminalId)).body.probe.status,"queued");
let probeJob=(await request(fixture.candidate,newToken,"next")).body.job;
assert.equal(probeJob.id,terminalId);assert.equal(probeJob.argv_json,'["pwd"]');assert.equal(probeJob.cwd,"/workspaces");
await request(fixture.candidate,newToken,"chunk",{id:terminalId,seq:0,kind:"stdout",text:"/workspaces\n"});
await request(fixture.candidate,newToken,"done",{id:terminalId,exit_code:0});
let terminalResult=(await terminalProbe(terminalId)).body.probe;
assert.equal(terminalResult.status,"completed");assert.equal(terminalResult.exit_code,0);assert.equal(terminalResult.output,"/workspaces\n");
const candidateSql=object("machine:"+fixture.candidate).context.storage.sql;
candidateSql.exec("UPDATE terminal_probe_receipts SET generation=2 WHERE id=?",terminalId);
assert.equal((await terminalProbe(terminalId)).status,409);
candidateSql.exec("UPDATE terminal_probe_receipts SET generation=1 WHERE id=?",terminalId);
candidateSql.exec("DELETE FROM commands WHERE id=?",terminalId);
assert.equal((await terminalProbe(terminalId)).body.probe.status,"unavailable");
assert.equal(candidateSql.exec("SELECT COUNT(*) AS n FROM commands WHERE id=?",terminalId)[0].n,0);
const expiredProbe="terminal_probe_"+"b".repeat(32);
await terminalProbe(expiredProbe);
object("machine:"+fixture.candidate).context.storage.sql.exec("UPDATE commands SET expires_at=unixepoch()-1 WHERE id=?",expiredProbe);
assert.equal((await terminalProbe(expiredProbe)).body.probe.status,"expired");
assert.equal((await request(fixture.candidate,newToken,"next")).body.job,null);
const overdueProbe="terminal_probe_"+"c".repeat(32);
await terminalProbe(overdueProbe);
await request(fixture.candidate,newToken,"next");
object("machine:"+fixture.candidate).context.storage.sql.exec("UPDATE commands SET started_at=unixepoch()-1000 WHERE id=?",overdueProbe);
assert.equal((await terminalProbe(overdueProbe)).body.probe.status,"running");
await request(fixture.candidate,newToken,"done",{id:overdueProbe,exit_code:0});

// Only the original archived generation may report its original running ID.
assert.equal((await request(fixture.previous,newToken,"done",{id:"unconfirmed_job",exit_code:0})).status,401);
assert.equal((await request(fixture.previous,oldToken,"done",{id:"never_claimed",exit_code:0})).status,403);
assert.equal((await request(fixture.previous,oldToken,"done",{id:"invented_job",exit_code:0})).status,403);
assert.equal((await request(fixture.previous,oldToken,"chunk",{id:"unconfirmed_job",seq:0,kind:"stdout",text:"late output\n"})).status,200);
// Rebind the old machine to a reviewed new generation: abandoned rows stay
// abandoned, while the old hash retains only its exact archived report scope.
const renewedToken="7".repeat(64),renewedTx="e".repeat(32);
await prepare(fixture.previous,renewedToken,renewedTx);
const renewedNonce=await probe(fixture.previous,renewedToken,renewedTx);
await transaction(fixture.previous,renewedToken,renewedTx,"begin-cutover");
await transaction(fixture.previous,renewedToken,renewedTx,"commit");
await executeReservedProbe(fixture.previous,renewedToken,renewedTx,renewedNonce);
assert.equal((await request(fixture.previous,renewedToken,"next")).body.job,null);
assert.equal((await request(fixture.previous,renewedToken,"done",{id:"unconfirmed_job",exit_code:0})).status,403);
assert.equal((await request(fixture.previous,oldToken,"done",{id:"unconfirmed_job",exit_code:0,error:""})).status,200);
assert.equal((await request(fixture.previous,oldToken,"done",{id:"unconfirmed_job",exit_code:0,error:""})).body.replayed,true);
assert.equal((await request(fixture.previous,oldToken,"done",{id:"unconfirmed_job",exit_code:1,error:""})).status,409);
assert.equal(fixture.prior.context.storage.sql.exec("SELECT original_json FROM detached_commands WHERE command_id='unconfirmed_job'")[0].original_json,originalArchive);
fixture.prior.context.storage.sql.exec("UPDATE commands SET finished_at=unixepoch()-90000 WHERE id='unconfirmed_job'");
fixture.prior.instance.putSetting("last_cleanup",0);
await request(fixture.previous,renewedToken,"ping");
assert.equal(fixture.prior.context.storage.sql.exec("SELECT COUNT(*) AS n FROM commands WHERE id='unconfirmed_job'")[0].n,1);
assert.equal(fixture.prior.context.storage.sql.exec("SELECT COUNT(*) AS n FROM chunks WHERE command_id='unconfirmed_job'")[0].n,1);

// Abort/rollback cannot restore dispatch to an explicitly retired generation.
fixture=await detachFixture();inspected=await fixture.inspect();
await fixture.detach(inspected.body.snapshot);
await transaction(fixture.candidate,newToken,fixture.candidateTx,"abort");
assert.equal((await request(fixture.previous,oldToken,"next")).body.job,null);
assert.equal(object("registry").instance.setting("detach_reservation"),null);
fixture=await detachFixture();inspected=await fixture.inspect();
await fixture.detach(inspected.body.snapshot);
await transaction(fixture.candidate,newToken,fixture.candidateTx,"commit");
await executeReservedProbe(fixture.candidate,newToken,fixture.candidateTx,fixture.candidateNonce);
await transaction(fixture.candidate,newToken,fixture.candidateTx,"rollback-prepare");
await transaction(fixture.candidate,newToken,fixture.candidateTx,"rollback");
assert.equal(JSON.parse(object("registry").instance.setting("active_target") || "null"),null);
assert.equal((await request(fixture.previous,oldToken,"next")).body.job,null);
// Legacy grant starts before retirement and resumes after its awaited body.
// Even an expired prior token must not allow the old generation to revive.
fixture=await detachFixture();inspected=await fixture.inspect();
fixture.prior.instance.putSetting("token_expires",fixture.now-1);
const hashBeforeGrantRace=fixture.prior.instance.setting("token_sha256");
const grantRaceRequest=new Request("https://internal/internal/grant",{method:"POST",body:JSON.stringify({token:laterToken})});
grantRaceRequest.json=async()=>{
  assert.equal((await fixture.detach(inspected.body.snapshot)).status,200);
  return {token:laterToken};
};
assert.equal((await fixture.prior.instance.fetch(grantRaceRequest)).status,409);
assert.equal(fixture.prior.instance.setting("token_sha256"),hashBeforeGrantRace);
assert.equal(fixture.prior.instance.setting("agent_generation"),"1");
console.log("AARIS_DETACH_PROTOCOL_PASS: opt-in, exact snapshots, permanent fence, uncertainty archive, lost-reply recovery, late-result scope, no replay, fixed live probe");
for (const value of objects.values()) value.db.close();
