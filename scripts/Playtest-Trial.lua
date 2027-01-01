-- Generated numeric coordinates and test name only. Never run on a normal map.
local id = "TOWER_TRIAL_MAP"
if not game.SinglePlayer() or game.GetMap() ~= id then return end
local startPos, endPos = Vector(TOWER_FROM), Vector(TOWER_TO)
local function site(t) return LerpVector(t, startPos, endPos) end
local function xyz(v) return {v.x, v.y, v.z} end
if SERVER then
    AddCSLuaFile()
    hook.Add("PlayerInitialSpawn", id, function(ply)
        hook.Remove("PlayerInitialSpawn", id)
        timer.Simple(2, function()
            if not IsValid(ply) or game.GetMap() ~= id then return end
            local mins,maxs = ply:GetHull()
            local function sweep(a,b)
                return util.TraceHull({start=a,endpos=b,mins=mins,maxs=maxs,
                    filter=ply,mask=MASK_PLAYERSOLID})
            end
            local up=Vector(0,0,4)
            local function clear(a,b)
                local r=sweep(a+up,b+up)
                return not r.Hit and not r.StartSolid and r.Fraction==1
            end
            local result={map=id,alive=ply:Alive(),grounded=ply:OnGround(),spawn=xyz(ply:GetPos()),
                distance=ply:GetPos():Distance(startPos),mins=xyz(mins),maxs=xyz(maxs),
                forward=clear(startPos,endPos),reverse=clear(endPos,startPos),supported=0}
            for n=0,8 do
                local p=site(n/8)
                local hit=sweep(p+up,p-up)
                if hit.HitWorld and not hit.StartSolid and hit.HitNormal.z>0.99 then
                    result.supported=result.supported+1
                end
            end
            result.props={}
            for _,prop in ipairs(ents.FindByClass("prop_physics")) do
                result.props[#result.props+1]={model=prop:GetModel(),at=xyz(prop:GetPos()),
                    physics=IsValid(prop:GetPhysicsObject())}
            end
            file.Write(id.."_server.json",util.TableToJSON(result))
        end)
    end)
else
    hook.Add("InitPostEntity",id,function()
        timer.Simple(4,function()
            if game.GetMap() ~= id then return end
            local samples={}
            for n=0,4 do
                samples[#samples+1]=xyz(render.GetLightColor(site(n/4)+Vector(0,0,56)))
            end
            file.Write(id.."_client.json",util.TableToJSON({map=id,light=samples}))
        end)
    end)
end
