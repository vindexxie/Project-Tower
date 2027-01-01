-- Developer smoke test. The launcher replaces this token with a unique test map name.
local id = "TOWER_TEST_MAP"
if not game.SinglePlayer() or game.GetMap() ~= id then return end
local function point(v) return {v.x, v.y, v.z} end

if SERVER then
    AddCSLuaFile()
    -- Probe actual engine collision with the player's standing hull. Never
    -- teleport the player or change movement controls to simulate a route.
    local function probe(ply, points, wallTarget)
        local mins, maxs = ply:GetHull()
        local function sweep(a, b)
            return util.TraceHull({ start = a, endpos = b, mins = mins, maxs = maxs,
                filter = ply, mask = MASK_PLAYERSOLID })
        end
        local result = { mins = point(mins), maxs = point(maxs), clear = 0, supported = 0 }
        for i, pos in ipairs(points) do
            local floor = sweep(pos, pos - Vector(0,0,12))
            if floor.HitWorld and not floor.StartSolid and floor.HitNormal.z > 0.99 then
                result.supported = result.supported + 1
            end
            if i > 1 then
                local leg = sweep(points[i-1], pos)
                if not leg.Hit and not leg.StartSolid and leg.Fraction == 1 then
                    result.clear = result.clear + 1
                else
                    result.obstruction = point(leg.HitPos)
                end
            end
        end
        local wall = sweep(points[#points], wallTarget)
        result.wall = wall.HitWorld and not wall.StartSolid and wall.Fraction < 1
        return result
    end
    hook.Add("PlayerInitialSpawn", id, function(ply)
        hook.Remove("PlayerInitialSpawn", id)
        timer.Simple(2, function()
            if not IsValid(ply) or not ply:Alive() then return end
            local prop
            for _, v in ipairs(ents.FindByClass("prop_physics")) do
                if v:GetModel() == "models/props_junk/wood_crate001a.mdl" then prop = v break end
            end
            local start = ply:GetPos()
            local data = {map = id, spawn = point(start), grounded = ply:OnGround(), crate = IsValid(prop)}
            data.route = probe(ply, {Vector(-144,-128,4), Vector(0,-128,4),
                Vector(176,-128,4), Vector(176,176,4)}, Vector(320,176,4))
            if not IsValid(prop) or not IsValid(prop:GetPhysicsObject()) then
                file.Write(id .. "_server.json", util.TableToJSON(data))
                return
            end
            local origin = prop:GetPos()
            data.crateStart = point(origin)
            local phys = prop:GetPhysicsObject()
            phys:Wake()
            phys:SetVelocity(Vector(0, 100, 0))
            if ply:OnGround() and ply:GetVelocity():Length() < 1 then
                ply:SetVelocity(Vector(100, 0, 0))
                data.pulse = true
            end
            timer.Simple(1, function()
                if not IsValid(ply) or not IsValid(prop) then return end
                data.moved = ply:GetPos():Distance(start)
                data.endPos = point(ply:GetPos())
                data.crateMoved = prop:GetPos():Distance(origin)
                data.alive = ply:Alive()
                file.Write(id .. "_server.json", util.TableToJSON(data))
            end)
        end)
    end)
else
    hook.Add("InitPostEntity", id, function()
        timer.Simple(4, function()
            local samples = {}
            for _, pos in ipairs({Vector(-144,-128,64),Vector(0,0,64),Vector(224,224,64),Vector(96,48,64)}) do
                samples[#samples+1] = point(render.GetLightColor(pos))
            end
            file.Write(id .. "_client.json",util.TableToJSON({map=id,light=samples}))
        end)
    end)
end
