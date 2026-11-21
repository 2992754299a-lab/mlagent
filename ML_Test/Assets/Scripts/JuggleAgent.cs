using UnityEngine;
using Unity.MLAgents;
using Unity.MLAgents.Sensors;
using Unity.MLAgents.Actuators;
public class JuggleAgent : Agent
{
    public Rigidbody ball;
    Rigidbody player;
    public float speed=30.0f;
    //碰撞检测变量
    float diff = 0.0f;
    float previousdiff = 0.0f;
    float previousY=5.0f;
    bool collied=false;
    public override void Initialize()
    {
        player = this.GetComponent<Rigidbody>();
    }
    public override void CollectObservations(VectorSensor sensor)
    {
        sensor.AddObservation(ball.transform.localPosition);
        sensor.AddObservation(ball.linearVelocity);  
        sensor.AddObservation(ball.rotation);  
        sensor.AddObservation(ball.angularVelocity);

        sensor.AddObservation(player.transform.localPosition); 
        sensor.AddObservation(player.linearVelocity);          
        sensor.AddObservation(player.rotation);                
        sensor.AddObservation(player.angularVelocity);  
    }
    public override void OnActionReceived(ActionBuffers actions)
    {
        Vector3 controlSignal = Vector3.zero;
        controlSignal.x=actions.ContinuousActions[0];
        controlSignal.z=actions.ContinuousActions[1];
        if (player.transform.localPosition.y == 1.0f)
        {
            controlSignal.y=actions.ContinuousActions[2]*10.0f;
        }
        player.AddForce(controlSignal*speed);
        diff = ball.transform.localPosition.y - previousY;
        if(diff > 0.0f && previousdiff<0.0f && collied)
        {
            AddReward(0.1f);
        }
        collied=false;
        previousdiff=diff;
        previousY=ball.transform.localPosition.y;
        if(ball.transform.localPosition.y<1.5f ||
        Mathf.Abs(player.transform.localPosition.x)>10.0f ||
        Mathf.Abs(player.transform.localPosition.z)> 10.0f)
        {
            EndEpisode();
        }
    }
    private void OnCollisionEnter(Collision collision)
    {
        if (collision.rigidbody == ball)
        {
            collied=true;
        }
    }
    public override void OnEpisodeBegin()
    {
        ball.transform.localPosition = new Vector3(0f,5.0f,0f);
        ball.linearVelocity=Vector3.zero;
        ball.rotation=Quaternion.Euler(Vector3.zero);
        ball.angularVelocity=Vector3.zero;

        player.transform.localPosition = Vector3.up;
        player.linearVelocity=Vector3.zero;
        player.rotation=Quaternion.Euler(Vector3.zero);
        player.angularVelocity=Vector3.zero;

        diff = 0.0f;
        previousdiff = 0.0f;
        previousY=5.0f;
        collied=false;
    }
}
