-- Host-only template. All substitutions are fixed-format map IDs and verified numbers.
local id = "TOWER_TRIAL_MAP"
if not game.SinglePlayer() or game.GetMap() ~= id then return end
local samples = {TOWER_SAMPLES}
local corners = {TOWER_CORNERS}
local function xyz(v) return {v.x,v.y,v.z} end
local function valid(p) return game.SinglePlayer() and game.GetMap()==id and IsValid(p) and p:Alive() end
local function flat(a,b) return Vector(a.x-b.x,a.y-b.y,0) end
if SERVER then
    AddCSLuaFile()
    hook.Add("PlayerInitialSpawn",id,function(p)
        hook.Remove("PlayerInitialSpawn",id)
        timer.Simple(2,function()
            if not valid(p) then return end
            local lo,hi=p:GetHull()
            local r={map=id,alive=p:Alive(),grounded=p:OnGround(),spawn=xyz(p:GetPos()),
                distance=p:GetPos():Distance(samples[1]),mins=xyz(lo),maxs=xyz(hi),
                forward=true,reverse=true,supported=0,sky=0,props={},heights={},visited=0,peak=p:GetPos().z}
            local function trace(a,b)
                return util.TraceHull({start=a,endpos=b,mins=lo,maxs=hi,mask=MASK_PLAYERSOLID,filter=p})
            end
            local function clear(a,b)
                local hit=trace(a,b)
                return not hit.Hit and not hit.StartSolid and hit.Fraction==1
            end
            local last
            for i,s in ipairs(samples) do
                local feet=trace(s+Vector(0,0,20),s-Vector(0,0,20))
                if feet.HitWorld and not feet.StartSolid and feet.HitNormal.z>0.7 then
                    r.supported=r.supported+1
                else r.bad=r.bad or i end
                r.heights[i]=feet.HitPos.z
                local here=feet.HitPos+Vector(0,0,4)
                if last then
                    if not clear(last,here) then r.forward=false r.bad=r.bad or i end
                    if not clear(here,last) then r.reverse=false r.bad=r.bad or i end
                end
                last=here
                if util.TraceLine({start=s+Vector(0,0,64),endpos=s+Vector(0,0,4096),filter=p}).HitSky then r.sky=r.sky+1 end
            end
            for _,prop in ipairs(ents.FindByClass("prop_physics")) do
                r.props[#r.props+1]={model=prop:GetModel(),at=xyz(prop:GetPos()),physics=IsValid(prop:GetPhysicsObject())}
            end
            file.Write(id.."_probes.json",util.TableToJSON(r))
            local untilTime=CurTime()+80
            -- Observe actual motion separately from the static sweeps. Require
            -- each successive station in order, including bends and endpoint.
            hook.Add("Think",id,function()
                if not valid(p) then hook.Remove("Think",id) return end
                local pos=p:GetPos()
                r.peak=math.max(r.peak,pos.z)
                while r.visited<#samples and pos:Distance(samples[r.visited+1])<22 do r.visited=r.visited+1 end
                if r.visited==#samples or CurTime()>untilTime then
                    hook.Remove("Think",id)
                    r.finish=xyz(pos)
                    file.Write(id.."_server.json",util.TableToJSON(r))
                end
            end)
        end)
    end)
else
    hook.Add("InitPostEntity",id,function()
        hook.Remove("InitPostEntity",id)
        local p=LocalPlayer()
        local begin=CurTime()+5
        local nextCorner=2
        local result={map=id,light={},views=0,complete=false}
        local pending,done
        local function finish(ok,reason)
            if done then return end
            done=true
            hook.Remove("CreateMove",id)
            result.complete=ok
            result.reason=reason
            if ok then pending=4 else pending=nil end
            timer.Simple(1,function()
                hook.Remove("PostRender",id)
                if game.GetMap()==id then file.Write(id.."_client.json",util.TableToJSON(result)) end
            end)
        end
        hook.Add("PostRender",id,function()
            if not pending or not valid(p) or gui.IsGameUIVisible() or p:GetViewEntity()~=p then return end
            local bytes=render.Capture({format="jpeg",quality=92,x=0,y=0,w=ScrW(),h=ScrH()})
            if bytes then
                file.Write(id.."_view"..pending..".jpg",bytes)
                result.views=result.views+1
                pending=nil
            end
        end)
        timer.Simple(3,function()
            if done or not valid(p) then finish(false,"spawn") return end
            for n=0,4 do
                result.light[n+1]=xyz(render.GetLightColor(samples[1+math.floor((#samples-1)*n/4)]+Vector(0,0,56)))
            end
            pending=1
        end)
        -- Single player only. Do not override real input, teleport, change
        -- collision or issue console commands. Release control on uncertainty.
        hook.Add("CreateMove",id,function(cmd)
            if cmd:CommandNumber()==0 or CurTime()<begin then return end
            if not valid(p) or CurTime()>begin+70 then finish(false,"player or timeout") return end
            if cmd:GetButtons()~=0 or
                cmd:GetMouseX()~=0 or cmd:GetMouseY()~=0 or cmd:GetForwardMove()~=0 or cmd:GetSideMove()~=0 then
                finish(false,"input") return
            end
            if gui.IsGameUIVisible() or p:GetViewEntity()~=p or p:GetMoveType()~=MOVETYPE_WALK then finish(false,"view or mode") return end
            local pos=p:GetPos()
            if nextCorner==2 and not result.started then
                if pos:Distance(samples[1])>8 or not p:OnGround() or p:GetVelocity():Length()>1 then finish(false,"start") return end
                result.started=true
            end
            local delta=flat(samples[corners[nextCorner]],pos)
            if delta:Length()<10 then
                if nextCorner==#corners then finish(true) return end
                nextCorner=nextCorner+1
                delta=flat(samples[corners[nextCorner]],pos)
            end
            if not pending and not result.mid and pos:Distance(samples[1])>math.min(512,samples[1]:Distance(samples[corners[2]])*0.8) then
                result.mid=true pending=2
            elseif not pending and not result.bend and nextCorner>=math.max(3,#corners-2) and
                flat(samples[corners[nextCorner-1]],pos):Length()>32 then
                result.bend=true pending=3
            end
            local angle=delta:Angle()
            angle.p=3
            cmd:SetViewAngles(angle)
            cmd:SetForwardMove(math.Clamp(delta:Length()*3,48,155))
        end)
    end)
end
