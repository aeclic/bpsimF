// Anvil bridge (fast batch path): same job as anvil_ReadBatch / anvil_WriteBatch, but it
// resolves the world once per call and walks the active solver set directly instead of
// going through the public per-body entry points (each of which re-resolves the world and
// re-validates the generation).
//
// Why a separate translation unit: this file needs box3d's internal headers.

#include "box3d/box3d.h"
#include "box3d/collision.h"

#include "physics_world.h"
#include "body.h"
#include "parallel_for.h"

#ifdef _WIN32
#define ANVIL_EXPORT __declspec(dllexport)
#else
#define ANVIL_EXPORT __attribute__((visibility("default")))
#endif

// Read transforms + velocities for a batch of bodies (fast path).
ANVIL_EXPORT void anvil_ReadBatchFast( b3WorldId worldId, const b3BodyId* bodies, int count, b3WorldTransform* transforms, b3Vec3* linearVelocities, b3Vec3* angularVelocities )
{
	b3World* world = b3GetWorldFromId( worldId );
	if ( world == NULL )
	{
		return;
	}

	for ( int i = 0; i < count; ++i )
	{
		b3BodyId bodyId = bodies[i];
		if ( bodyId.index1 <= 0 || bodyId.index1 > world->bodies.count )
		{
			continue;
		}

		b3Body* body = b3Array_Get( world->bodies, bodyId.index1 - 1 );
		if ( body->generation != bodyId.generation )
		{
			continue;
		}

		b3SolverSet* set = b3Array_Get( world->solverSets, body->setIndex );
		b3BodySim* sim = b3Array_Get( set->bodySims, body->localIndex );

		transforms[i] = sim->transform;

		b3BodyState* state = b3GetBodyState( world, body );
		if ( state != NULL )
		{
			linearVelocities[i] = state->linearVelocity;
			angularVelocities[i] = state->angularVelocity;
		}
		else
		{
			linearVelocities[i] = b3Vec3_zero;
			angularVelocities[i] = b3Vec3_zero;
		}
	}
}

// Push transforms + velocities for a batch of bodies (fast path).
ANVIL_EXPORT void anvil_WriteBatchFast( b3WorldId worldId, const b3BodyId* bodies, int count, const b3WorldTransform* transforms, const b3Vec3* linearVelocities, const b3Vec3* angularVelocities )
{
	b3World* world = b3GetWorldFromId( worldId );
	if ( world == NULL )
	{
		return;
	}

	for ( int i = 0; i < count; ++i )
	{
		b3BodyId bodyId = bodies[i];
		if ( bodyId.index1 <= 0 || bodyId.index1 > world->bodies.count )
		{
			continue;
		}

		b3Body* body = b3Array_Get( world->bodies, bodyId.index1 - 1 );
		if ( body->generation != bodyId.generation )
		{
			continue;
		}

		b3SolverSet* set = b3Array_Get( world->solverSets, body->setIndex );
		b3BodySim* sim = b3Array_Get( set->bodySims, body->localIndex );

		b3WorldTransform transform = transforms[i];
		b3Vec3 translation = b3SubPos( transform.p, sim->transform.p );
		b3Quat current = sim->transform.q;
		float sign = b3DotQuat( transform.q, current ) < 0.0f ? -1.0f : 1.0f;
		b3Vec3 rotation = b3MulSub( transform.q.v, sign, current.v );
		float scalar = transform.q.s - sign * current.s;
		if ( b3LengthSquared( translation ) > 1e-8f || b3LengthSquared( rotation ) + scalar * scalar > 1e-12f )
		{
			b3Body_SetTransform( bodyId, transform.p, transform.q );
		}

		b3BodyState* state = b3GetBodyState( world, body );
		if ( state != NULL )
		{
			state->linearVelocity = linearVelocities[i];
			state->angularVelocity = angularVelocities[i];
		}
	}
}

typedef struct AnvilGravityBatch
{
	b3World* world;
	const b3BodyId* bodies;
	const float* gravityFactors;
	const float* invMasses;
	int count;
	b3Vec3 gravity;
	float timeStep;
	float maxLinearSpeed;
	float maxLinearSpeedSq;
} AnvilGravityBatch;

static void anvil_ApplyGravityRange( int start, int end, int workerIndex, void* context )
{
	( void )workerIndex;
	const AnvilGravityBatch* batch = context;
	b3World* world = batch->world;
	b3Body* bodyData = world->bodies.data;
	int bodyCount = world->bodies.count;
	b3SolverSet* awakeSet = world->solverSets.data + b3_awakeSet;
	b3BodyState* awakeStates = awakeSet->bodyStates.data;
	b3BodySim* awakeSims = awakeSet->bodySims.data;
	const b3BodyId* bodies = batch->bodies;
	const float* gravityFactors = batch->gravityFactors;
	const float* invMasses = batch->invMasses;
	b3Vec3 gravity = batch->gravity;
	float timeStep = batch->timeStep;
	float maxSpeed = batch->maxLinearSpeed;
	float maxSpeedSq = batch->maxLinearSpeedSq;

	for ( int i = start; i < end; ++i )
	{
		float invMass = invMasses[i];
		float gFactor = gravityFactors[i];
		if ( invMass <= 0.0f || gFactor == 0.0f )
		{
			continue;
		}
		b3BodyId bodyId = bodies[i];
		if ( bodyId.index1 <= 0 || bodyId.index1 > bodyCount )
		{
			continue;
		}
		b3Body* body = bodyData + ( bodyId.index1 - 1 );
		if ( body->generation != bodyId.generation || body->setIndex != b3_awakeSet )
		{
			continue;
		}
		int localIndex = body->localIndex;
		b3BodyState* state = awakeStates + localIndex;
		b3BodySim* bodySim = awakeSims + localIndex;
		b3Vec3 impulse = b3MulSV( timeStep * gFactor / invMass, gravity );
		state->linearVelocity = b3MulAdd( state->linearVelocity, bodySim->invMass, impulse );
		if ( b3LengthSquared( state->linearVelocity ) > maxSpeedSq )
		{
			state->linearVelocity = b3MulSV( maxSpeed, b3Normalize( state->linearVelocity ) );
		}
	}
}

// Apply per-body gravity impulse in one native call (parallelized for large worlds).
ANVIL_EXPORT void anvil_ApplyGravityBatch( b3WorldId worldId, const b3BodyId* bodies,
	const float* gravityFactors, const float* invMasses, int count, b3Vec3 gravity, float timeStep, int wake )
{
	b3World* world = b3GetWorldFromId( worldId );
	if ( world == NULL || count <= 0 )
	{
		return;
	}
	bool hasGravity = gravity.x != 0.0f || gravity.y != 0.0f || gravity.z != 0.0f;
	if ( !hasGravity && !wake )
	{
		return;
	}
	if ( wake )
	{
		for ( int i = 0; i < count; ++i )
		{
			if ( invMasses[i] <= 0.0f || gravityFactors[i] == 0.0f )
			{
				continue;
			}
			b3Body_SetAwake( bodies[i], true );
		}
	}
	if ( !hasGravity )
	{
		return;
	}
	float maxSpeed = world->maxLinearSpeed;
	AnvilGravityBatch batch = {
		world, bodies, gravityFactors, invMasses, count, gravity, timeStep, maxSpeed, maxSpeed * maxSpeed
	};
	if ( !world->locked && world->workerCount > 1 && count >= 4096 )
	{
		b3ParallelFor( world, anvil_ApplyGravityRange, count, 1024, &batch, "Anvil gravity batch" );
	}
	else
	{
		anvil_ApplyGravityRange( 0, count, 0, &batch );
	}
}

typedef struct AnvilReadDampBatch
{
	b3World* world;
	const b3BodyId* bodies;
	const float* linearFactors;
	const float* angularFactors;
	b3WorldTransform* transforms;
	b3Vec3* linearVelocities;
	b3Vec3* angularVelocities;
} AnvilReadDampBatch;

static void anvil_ReadDampRange( int start, int end, int workerIndex, void* context )
{
	( void )workerIndex;
	const AnvilReadDampBatch* batch = context;
	b3World* world = batch->world;
	b3Body* bodyData = world->bodies.data;
	int bodyCount = world->bodies.count;
	b3SolverSet* solverSets = world->solverSets.data;
	b3SolverSet* awakeSet = solverSets + b3_awakeSet;
	b3BodyState* awakeStates = awakeSet->bodyStates.data;
	b3BodySim* awakeSims = awakeSet->bodySims.data;
	const b3BodyId* bodies = batch->bodies;
	const float* linearFactors = batch->linearFactors;
	const float* angularFactors = batch->angularFactors;
	b3WorldTransform* transforms = batch->transforms;
	b3Vec3* linearVelocities = batch->linearVelocities;
	b3Vec3* angularVelocities = batch->angularVelocities;

	for ( int i = start; i < end; ++i )
	{
		b3BodyId bodyId = bodies[i];
		if ( bodyId.index1 <= 0 || bodyId.index1 > bodyCount )
		{
			continue;
		}
		b3Body* body = bodyData + ( bodyId.index1 - 1 );
		if ( body->generation != bodyId.generation )
		{
			continue;
		}
		int setIndex = body->setIndex;
		int localIndex = body->localIndex;
		if ( setIndex == b3_awakeSet )
		{
			b3BodySim* sim = awakeSims + localIndex;
			b3BodyState* state = awakeStates + localIndex;
			transforms[i] = sim->transform;
			float lf = linearFactors[i];
			float af = angularFactors[i];
			b3Vec3 lin = lf != 1.0f ? b3MulSV( lf, state->linearVelocity ) : state->linearVelocity;
			b3Vec3 ang = af != 1.0f ? b3MulSV( af, state->angularVelocity ) : state->angularVelocity;
			if ( lf != 1.0f ) state->linearVelocity = lin;
			if ( af != 1.0f ) state->angularVelocity = ang;
			linearVelocities[i] = lin;
			angularVelocities[i] = ang;
		}
		else
		{
			b3SolverSet* set = solverSets + setIndex;
			b3BodySim* sim = set->bodySims.data + localIndex;
			transforms[i] = sim->transform;
			linearVelocities[i] = b3Vec3_zero;
			angularVelocities[i] = b3Vec3_zero;
		}
	}
}

// Read transforms + velocities and apply per-body damping directly to awake native states.
// Eliminates PendingDamping round-trip uploads on the following frame.
ANVIL_EXPORT void anvil_ReadBatchAndDamp( b3WorldId worldId, const b3BodyId* bodies, int count,
	const float* linearFactors, const float* angularFactors,
	b3WorldTransform* transforms, b3Vec3* linearVelocities, b3Vec3* angularVelocities )
{
	b3World* world = b3GetWorldFromId( worldId );
	if ( world == NULL || count <= 0 )
	{
		return;
	}
	AnvilReadDampBatch batch = {
		world, bodies, linearFactors, angularFactors, transforms, linearVelocities, angularVelocities
	};
	if ( !world->locked && world->workerCount > 1 && count >= 4096 )
	{
		b3ParallelFor( world, anvil_ReadDampRange, count, 1024, &batch, "Anvil read+damp batch" );
	}
	else
	{
		anvil_ReadDampRange( 0, count, 0, &batch );
	}
}
